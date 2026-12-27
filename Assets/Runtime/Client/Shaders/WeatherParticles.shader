Shader "Hidden/Ninth Age/Weather Particles"
{
    // Rain, snow and wind-blown particles (sand, dust, ash, leaves, pollen) round the camera, drawn by
    // WeatherParticles.cs with one procedural draw per kind: no mesh, no buffers, no CPU work per particle.
    // Every particle is a fixed point in a box of world space that wraps round the camera, so the camera moves
    // through them; the box drifts with the wind and the fall speed. Rain and snow stop on whatever is above the ground
    // round the camera (roofs, canopies, rocks: the rain shelter map), and splashes land on it.
    Properties
    {
        _NAParticleKind ("Kind (0 rain, 1 snow, 2 sand, 3 dust, 4 ash, 5 leaves, 6 pollen, 7 splashes)", Float) = 0
        _NAParticleBox ("Box: half width m, height m, bottom below anchor m, density falloff with height", Vector) = (22, 30, 10, 0)
        _NAParticleAnchor ("Anchor: camera x, anchor height, camera z", Vector) = (0, 0, 0, 0)
        _NAParticleDrift ("Drift (m, wrapped to the box)", Vector) = (0, 0, 0, 0)
        _NAParticleVelocity ("Velocity m/s, w streak seconds", Vector) = (0, -9, 0, 0.03)
        _NAParticleSize ("Size: min m, max m, opacity, share drawn as soft puffs", Vector) = (0.001, 0.0015, 0.2, 0)
        _NAParticleColor ("Colour, w share of glowing embers", Color) = (1, 1, 1, 0)
        _NAParticleFlutter ("Flutter: amplitude m, rate, spin rate, 0", Vector) = (0, 0, 0, 0)
        // Splashes are not drawn over water (the water marks its pixels with stencil bit 64): 6 = NotEqual for
        // splashes, 8 = Always for everything else.
        [Enum(UnityEngine.Rendering.CompareFunction)] _NAStencilComp ("Stencil test", Float) = 8
    }

    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent" "RenderType"="Transparent" "IgnoreProjector"="True" }

        Pass
        {
            Name "WeatherParticles"
            Blend One OneMinusSrcAlpha
            ZWrite Off
            ZTest LEqual
            Cull Off
            Stencil
            {
                Ref 64
                ReadMask 64
                Comp [_NAStencilComp]
            }

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
            #include "Weather.hlsl"

            #define KIND_RAIN 0
            #define KIND_SNOW 1
            #define KIND_SAND 2
            #define KIND_DUST 3
            #define KIND_ASH 4
            #define KIND_LEAVES 5
            #define KIND_POLLEN 6
            #define KIND_SPLASH 7

            #define SHAPE_STREAK 0
            #define SHAPE_PUFF 1
            #define SHAPE_FLAKE 2
            #define SHAPE_LEAF 3
            #define SHAPE_EMBER 4
            #define SHAPE_RIPPLE 5

            #define SPLASH_SECONDS 0.2
            #define NO_SHELTER -100000.0

            CBUFFER_START(UnityPerMaterial)
                float _NAParticleKind;
                float4 _NAParticleBox;
                float4 _NAParticleAnchor;
                float4 _NAParticleDrift;
                float4 _NAParticleVelocity;
                float4 _NAParticleSize;
                float4 _NAParticleColor;
                float4 _NAParticleFlutter;
                float _NAStencilComp;
                float4 _NAGrassCoverRect;
            CBUFFER_END

            // Splashes: the grass cover map of the tile under the camera (R grass density, one texel per metre from the
            // tile's corner), and _NAGrassCoverRect = its corner (world x, z), w 1 when there is one. A splash on grassy
            // ground is not drawn: the drop falls into the grass.
            TEXTURE2D(_NAGrassCover);
            float4 _NAGrassCover_TexelSize;
            SAMPLER(sampler_linear_clamp);

            // The rain shelter map (WeatherParticles.cs): R the height where rain falling straight down first hits
            // something, G 1 where that is the ground (a terrain) and not a roof, rock or other object, in cells round the
            // camera. x, y the corner (world x, z), z cell size (m), w cells across (0 = none yet).
            TEXTURE2D(_NARainShelter);
            float4 _NARainShelterRect;

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;          // -1..1 across the quad
                nointerpolation float4 colorShape : TEXCOORD1;   // rgb lit colour, a shape
                nointerpolation float alpha : TEXCOORD2;
                float eyeDepth : TEXCOORD3;
            };

            uint ParticleHash(uint x)
            {
                x ^= x >> 16; x *= 0x7feb352du;
                x ^= x >> 15; x *= 0x846ca68bu;
                x ^= x >> 16;
                return x;
            }

            float4 ParticleRandom(uint particle, uint salt)
            {
                uint h = ParticleHash(particle * 4u + salt * 0x9E3779B9u);
                uint a = ParticleHash(h), b = ParticleHash(a), c = ParticleHash(b);
                return float4(h, a, b, c) * (1.0 / 4294967296.0);
            }

            // Where rain falling down onto a place stops, or NO_SHELTER when nothing is in the way within the map.
            float2 RainShelterAt(float2 xz)
            {
                int cells = (int)_NARainShelterRect.w;
                if (cells < 1)
                    return float2(NO_SHELTER, 0.0);
                int2 cell = (int2)floor((xz - _NARainShelterRect.xy) / _NARainShelterRect.z);
                if (any(cell < 0) || any(cell >= cells))
                    return float2(NO_SHELTER, 0.0);
                return LOAD_TEXTURE2D_LOD(_NARainShelter, cell, 0).rg;
            }

            float RainShelterHeight(float2 xz)
            {
                return RainShelterAt(xz).x;
            }

            // How much grass grows at a place on the tile under the camera, 0 where it is not known.
            float GrassCoverAt(float2 xz)
            {
                if (_NAGrassCoverRect.w < 0.5)
                    return 0.0;
                float2 uv = (xz - _NAGrassCoverRect.xy + 0.5) * _NAGrassCover_TexelSize.xy;
                if (any(uv < 0.0) || any(uv > 1.0))
                    return 0.0;
                return SAMPLE_TEXTURE2D_LOD(_NAGrassCover, sampler_linear_clamp, uv, 0).r;
            }

            Varyings Vert(uint vertexID : SV_VertexID)
            {
                Varyings o = (Varyings)0;
                uint particle = vertexID / 6u;
                uint corner = vertexID % 6u;
                float2 q = float2(corner == 1u || corner == 2u || corner == 4u ? 1.0 : -1.0,
                                  corner == 2u || corner == 4u || corner == 5u ? 1.0 : -1.0);
                o.uv = q;

                int kind = (int)(_NAParticleKind + 0.5);
                float4 seed = ParticleRandom(particle, 1u);
                float4 look = ParticleRandom(particle, 2u);

                // A fixed point of the drifting world, wrapped into the box round the camera.
                float3 size = float3(2.0 * _NAParticleBox.x, _NAParticleBox.y, 2.0 * _NAParticleBox.x);
                float3 boxMin = float3(_NAParticleAnchor.x - _NAParticleBox.x, _NAParticleAnchor.y - _NAParticleBox.z,
                                       _NAParticleAnchor.z - _NAParticleBox.x);
                float3 p = boxMin + size * frac((seed.xyz * size + _NAParticleDrift.xyz - boxMin) / size);
                float3 boxUnit = (p - boxMin) / size;

                // A splash lands somewhere new on each short life, on what the rain hits there.
                float splashAge = 0.0;
                float splashGrass = 0.0;
                if (kind == KIND_SPLASH)
                {
                    float period = SPLASH_SECONDS * (2.5 + 2.0 * seed.w);
                    float cycle = _Time.y / period + seed.z;
                    splashAge = frac(cycle) * period;
                    float4 spot = ParticleRandom(particle * 7919u + (uint)floor(cycle), 3u);
                    p.xz = _NAParticleAnchor.xz + (spot.xy * 2.0 - 1.0) * _NAParticleBox.x;
                    float2 landing = RainShelterAt(p.xz);
                    p.y = landing.x + 0.04;
                    // On the ground, a drop that falls into grass makes no splash to see.
                    splashGrass = landing.y > 0.5 ? smoothstep(0.15, 0.45, GrassCoverAt(p.xz)) : 0.0;
                    boxUnit = float3(0.5, 0.5, 0.5);
                }

                // Flakes, leaves and motes wander about their point; the wander is bounded, so it never builds up.
                float time = _Time.y;
                float phase = seed.w * 6.2831853;
                float rate = _NAParticleFlutter.y * (0.7 + 0.6 * look.w);
                p += _NAParticleFlutter.x * float3(sin(time * rate + phase), 0.5 * sin(time * rate * 1.7 + 2.0 * phase),
                                                   cos(time * rate * 0.8 + 3.0 * phase));

                // Shape and size.
                int shape = SHAPE_STREAK;
                if (kind == KIND_SPLASH) shape = SHAPE_RIPPLE;
                else if (kind == KIND_SNOW) shape = SHAPE_FLAKE;
                else if (kind == KIND_LEAVES) shape = SHAPE_LEAF;
                else if (kind == KIND_POLLEN) shape = SHAPE_FLAKE;
                else if (kind == KIND_ASH) shape = SHAPE_FLAKE;
                if (kind != KIND_RAIN && kind != KIND_SPLASH && look.x < _NAParticleSize.w) shape = SHAPE_PUFF;
                if (kind == KIND_ASH && look.x > 1.0 - _NAParticleColor.w) shape = SHAPE_EMBER;
                float radius = lerp(_NAParticleSize.x, _NAParticleSize.y, look.y * look.y);
                if (shape == SHAPE_PUFF) radius *= 220.0;

                // Fade at the box's sides, top and bottom, so the wrap is never seen, and right next to the eye.
                float3 camera = GetCameraPositionWS();
                float2 side = abs(p.xz - _NAParticleAnchor.xz) / _NAParticleBox.x;
                float fade = 1.0 - smoothstep(0.7, 1.0, max(side.x, side.y));
                fade *= smoothstep(0.0, 0.08, boxUnit.y) * (1.0 - smoothstep(0.85, 1.0, boxUnit.y));
                // Blown sand, dust and spindrift hug the ground: thicker low down.
                fade *= exp(-_NAParticleBox.w * boxUnit.y);
                float distanceToEye = length(p - camera);
                fade *= smoothstep(0.3, 1.2, distanceToEye);
                // Rain and snow stop on roofs, canopies and rocks; a splash needs something to land on and lives briefly.
                if (kind == KIND_RAIN || kind == KIND_SNOW)
                    fade *= p.y > RainShelterHeight(p.xz) ? 1.0 : 0.0;
                if (kind == KIND_SPLASH)
                {
                    fade = p.y > NO_SHELTER + 1.0 && splashAge < SPLASH_SECONDS ? 1.0 - splashAge / SPLASH_SECONDS : 0.0;
                    fade *= 1.0 - smoothstep(0.6, 1.0, length(p.xz - _NAParticleAnchor.xz) / _NAParticleBox.x);
                    fade *= 1.0 - splashGrass;
                    radius = lerp(0.3, 1.0, splashAge / SPLASH_SECONDS) * _NAParticleSize.y;
                }

                // Light: the sky and cloud light the weather publishes, and the sun after the clouds.
                float3 toEye = (camera - p) / max(distanceToEye, 1e-3);
                float mu = dot(-toEye, _NAWeatherSunDirection.xyz);
                float3 ambient = max(_NAWeatherFogLight.rgb, 0.0);
                float3 sun = max(_NAWeatherSunLight.rgb, 0.0);
                float3 albedo = _NAParticleColor.rgb * lerp(0.8, 1.2, look.z);
                float3 color;
                float alpha = _NAParticleSize.z * fade;
                if (kind == KIND_RAIN || kind == KIND_SPLASH)
                {
                    // Each drop bends the bright sky above it into the eye, so rain reads lighter than the dim land
                    // behind it, even in a storm; and it glints when it faces the sun.
                    color = ambient * 2.5 + sun * (0.2 + 6.0 * NAWeatherPhase(mu, 0.85)) + 0.015;
                    alpha *= lerp(0.6, 1.0, look.z);
                }
                else if (shape == SHAPE_EMBER)
                {
                    float flicker = 0.6 + 0.4 * sin(time * (6.0 + 5.0 * look.w) + phase);
                    color = float3(5.0, 1.4, 0.3) * flicker;
                    alpha = fade;
                }
                else
                {
                    // Thin flakes and leaves let light through, brightest against the sun.
                    // Small flakes and grains take light from the whole sky above, not the dimmer average round the horizon.
                    float through = (kind == KIND_LEAVES || kind == KIND_POLLEN || kind == KIND_SNOW) ? 1.0 : 0.3;
                    color = albedo * (ambient * 1.8 + sun * (0.5 + through * 4.0 * NAWeatherPhase(mu, 0.6)));
                    if (shape == SHAPE_PUFF) alpha *= 0.12;
                }

                // Build the quad.
                float4 positionCS;
                if (shape == SHAPE_STREAK)
                {
                    // A streak from where the particle is to where it was a moment ago, at least a pixel wide.
                    float stretch = _NAParticleVelocity.w * lerp(0.7, 1.3, look.w);
                    float3 tail = p - _NAParticleVelocity.xyz * stretch;
                    float3 along = lerp(tail, p, 0.5 + 0.5 * q.y);
                    float4 headCS = TransformWorldToHClip(p);
                    float4 tailCS = TransformWorldToHClip(tail);
                    float2 screen = _ScreenParams.xy;
                    float2 headPx = headCS.xy / max(headCS.w, 1e-4) * screen;
                    float2 tailPx = tailCS.xy / max(tailCS.w, 1e-4) * screen;
                    float2 direction = headPx - tailPx;
                    direction = dot(direction, direction) > 1e-6 ? normalize(direction) : float2(0.0, 1.0);
                    float2 across = float2(-direction.y, direction.x);
                    positionCS = TransformWorldToHClip(along);
                    float pixelsPerMetre = screen.y * 0.5 * UNITY_MATRIX_P[1][1] / max(positionCS.w, 1e-4);
                    float widthPx = 2.0 * radius * pixelsPerMetre;
                    float drawnPx = max(widthPx, 1.6);
                    alpha *= saturate(widthPx / drawnPx) * 4.0;   // the same light spread over more pixels
                    alpha = min(alpha, 1.0);
                    positionCS.xy += across * (q.x * 0.5 * drawnPx) / screen * 2.0 * positionCS.w;
                }
                else if (shape == SHAPE_RIPPLE)
                {
                    // A ring spreading flat on the surface the drop hit.
                    positionCS = TransformWorldToHClip(p + float3(q.x, 0.0, q.y) * radius);
                }
                else if (shape == SHAPE_LEAF)
                {
                    // Leaves tumble about their own axis.
                    float3 axis = normalize(seed.xyz - 0.5 + float3(0.0, 0.0, 1e-3));
                    float angle = time * _NAParticleFlutter.z * (0.5 + look.w) + phase;
                    float3 helper = abs(axis.y) < 0.9 ? float3(0.0, 1.0, 0.0) : float3(1.0, 0.0, 0.0);
                    float3 u = normalize(cross(axis, helper));
                    float3 v = cross(axis, u);
                    float3 t1 = u * cos(angle) + v * sin(angle);
                    float3 world = p + (q.x * t1 + q.y * 0.55 * axis) * radius;
                    positionCS = TransformWorldToHClip(world);
                    color = albedo * (ambient * (0.6 + 0.4 * abs(dot(cross(t1, axis), toEye))) +
                                      sun * (0.35 + 3.0 * NAWeatherPhase(mu, 0.6)));
                }
                else
                {
                    // Flakes, embers, motes and puffs face the eye.
                    float3 viewP = TransformWorldToView(p);
                    float pixelsPerMetre = _ScreenParams.y * 0.5 * UNITY_MATRIX_P[1][1] / max(-viewP.z, 1e-3);
                    float drawn = max(radius, 0.75 / pixelsPerMetre);
                    alpha *= min(1.0, (radius * radius) / (drawn * drawn) * (shape == SHAPE_PUFF ? 1.0 : 2.0));
                    viewP.xy += q * drawn;
                    positionCS = TransformWViewToHClip(viewP);
                }

                o.positionCS = positionCS;
                o.colorShape = float4(color, shape);
                o.alpha = saturate(alpha);
                o.eyeDepth = positionCS.w;
                return o;
            }

            float4 Frag(Varyings i) : SV_Target
            {
                int shape = (int)(i.colorShape.a + 0.5);
                float2 q = i.uv;
                float a;
                if (shape == SHAPE_STREAK)
                    a = (1.0 - q.x * q.x) * smoothstep(-1.0, -0.2, q.y) * (1.0 - 0.3 * smoothstep(0.6, 1.0, q.y));
                else if (shape == SHAPE_PUFF)
                    a = exp(-3.5 * dot(q, q));
                else if (shape == SHAPE_LEAF)
                    a = 1.0 - smoothstep(0.85, 1.0, q.x * q.x + pow(abs(q.y), 1.4));
                else if (shape == SHAPE_RIPPLE)
                {
                    float r = length(q);
                    a = smoothstep(0.55, 0.8, r) * (1.0 - smoothstep(0.85, 1.0, r)) + 0.35 * (1.0 - smoothstep(0.0, 0.3, r));
                }
                else
                    a = 1.0 - smoothstep(0.35, 1.0, length(q));

                // Fade where the particle meets the ground or a wall, so it never ends in a hard line.
                float2 uv = i.positionCS.xy / _ScaledScreenParams.xy;
                float sceneDepth = LinearEyeDepth(SampleSceneDepth(uv), _ZBufferParams);
                a *= saturate((sceneDepth - i.eyeDepth) / (shape == SHAPE_PUFF ? 1.5 : shape == SHAPE_RIPPLE ? 0.03 : 0.15));

                a *= i.alpha;
                return float4(i.colorShape.rgb * a, a);
            }
            ENDHLSL
        }
    }
    Fallback Off
}
