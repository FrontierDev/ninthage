using Game.Editor.WorldEditorV2.Data;
using System;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.UI
{
    public sealed partial class WorldEditorV2Window
    {
        private static readonly string[] STRUCTURE_VIEWS =
        {
            "Structural orientation", "Structural coherence", "Local relief (RMS)",
            "Mountain belt suitability", "Massif suitability", "Basin suitability"
        };
        private GeologyStructuralField _geologyStructure;
        private Texture2D[] _geologyStructureViews;
        private string _geologyStructureError;
        private bool _showGeologyStructure, _structureHasSample;
        private int _structureView;
        private double _structureX, _structureZ;
        private GeologyStructuralField.Sample _structureSample;

        private bool StructureCurrent => _geologyStructure != null
            && _geologyStructureViews != null && _geologyStructure.SourceKey == _geologyKey;

        private Texture2D StructureMapPreview => StructureCurrent
            ? _geologyStructureViews[_structureView] : RefinementMapPreview;

        private void ReleaseGeologyStructure()
        {
            DestroyDrainageViews(_geologyStructureViews);
            _geologyStructureViews = null;
            _geologyStructure = null;
            _geologyStructureError = null;
            _structureHasSample = false;
            _structureView = 0;
            _showGeologyStructure = false;
        }

        private static Color32 StructureRamp(double value)
        {
            var t = (float)Math.Clamp(value,0d,1d);
            var low = new Color32(38,51,67,255);
            var mid = new Color32(74,157,164,255);
            var high = new Color32(247,207,110,255);
            return t <= .5f ? Color32.Lerp(low,mid,2f*t) : Color32.Lerp(mid,high,2f*t-1f);
        }

        private static Color32 StructureOrientation(GeologyStructuralField.Sample sample)
        {
            // Periodic hue at 0/180 degrees; no dominant hue in incoherent terrain.
            var hue = (float)(sample.Azimuth/180d);
            return Color32.Lerp(new Color32(72,76,82,255),
                (Color32)Color.HSVToRGB(hue,.75f,.9f),(float)sample.Coherence);
        }

        private static Color32[][] BuildStructurePixels(GeologyStructuralField field)
        {
            var pixels = new Color32[STRUCTURE_VIEWS.Length][];
            for (var k=0;k<pixels.Length;k++) pixels[k]=new Color32[field.Width*field.Depth];
            for (var z=0;z<field.Depth;z++)
            {
                if ((z&15)==0 && EditorUtility.DisplayCancelableProgressBar("Geology",
                    "Build structural diagnostic maps",z/(float)field.Depth))
                    throw new OperationCanceledException();
                var wz=z==field.Depth-1 ? field.MinZ+field.ExtentZ : field.MinZ+z*field.ExtentZ/(field.Depth-1d);
                for (var x=0;x<field.Width;x++)
                {
                    var wx=x==field.Width-1 ? field.MinX+field.ExtentX : field.MinX+x*field.ExtentX/(field.Width-1d);
                    // Exact final coordinates use the registered endpoint.
                    if (!field.TrySampleAt(wx,wz,out var s))
                        throw new InvalidOperationException("Structural map registration failed.");
                    var i=z*field.Width+x;
                    pixels[0][i]=StructureOrientation(s);
                    pixels[1][i]=StructureRamp(s.Coherence);
                    pixels[2][i]=StructureRamp(s.Relief/200d);
                    pixels[3][i]=StructureRamp(s.Belt);
                    pixels[4][i]=StructureRamp(s.Massif);
                    pixels[5][i]=StructureRamp(s.Basin);
                }
            }
            return pixels;
        }

        private void BuildGeologyStructure()
        {
            if (_geologyBlocked || _provider==null || _geologyKey==null) return;
            var provider=_provider;
            var key=_geologyKey;
            QueueGeology(() =>
            {
                Texture2D[] views=null;
                try
                {
                    if (AzgaarEnvironmentalFields.TerrainKey(provider.SourcePath)!=key)
                        throw new InvalidOperationException("Original source changed; reopen world.");
                    var field=GeologyStructuralField.Build(provider,key,(label,p) =>
                    {
                        if (EditorUtility.DisplayCancelableProgressBar("Geology",label,p))
                            throw new OperationCanceledException();
                    });
                    var pixels=BuildStructurePixels(field);
                    views=CreateDerivedViews(pixels,field.Width,field.Depth);
                    if (!ReferenceEquals(provider,_provider) || key!=_geologyKey
                        || EditorApplication.isPlayingOrWillChangePlaymode
                        || AzgaarEnvironmentalFields.TerrainKey(provider.SourcePath)!=key)
                        throw new OperationCanceledException("Structural source changed.");
                    DestroyDrainageViews(_geologyStructureViews);
                    _geologyStructure=field;
                    _geologyStructureViews=views; views=null;
                    _structureHasSample=false;
                    _geologyStructureError=null;
                    _showGeologyStructure=true;
                }
                catch (OperationCanceledException) { _geologyStructureError="Structural analysis canceled."; }
                catch (Exception e) { _geologyStructureError=e.Message; }
                finally { DestroyDrainageViews(views); }
            });
        }

        private void StructureClick(double x,double z,double metresPerPoint)
        {
            if (!GeologyStage || !_showGeologyStructure || !StructureCurrent || IsBusy) return;
            _structureHasSample=_geologyStructure.TrySampleAt(x,z,out _structureSample);
            _structureX=x; _structureZ=z;
            Repaint();
        }

        private void DrawStructureOverlay(Func<double,double,Vector2> project)
        {
            if (Event.current.type!=EventType.Repaint || !StructureCurrent || !_structureHasSample) return;
            var p=project(_structureX,_structureZ);
            if (!float.IsFinite(p.x) || !float.IsFinite(p.y)) return;
            using (new Handles.DrawingScope(Color.white))
            {
                Handles.DrawWireDisc(p,Vector3.forward,5f);
                if (_structureSample.Coherence>=.05d)
                {
                    var a=_structureSample.Azimuth*Math.PI/180d;
                    var dx=Math.Sin(a)*1000d; var dz=Math.Cos(a)*1000d;
                    var left=project(_structureX-dx,_structureZ-dz);
                    var right=project(_structureX+dx,_structureZ+dz);
                    if (float.IsFinite(left.x) && float.IsFinite(left.y)
                        && float.IsFinite(right.x) && float.IsFinite(right.y))
                        Handles.DrawLine(left,right);
                }
            }
        }

        private void DrawStructureControls()
        {
            DrawInspectorHeading("Original heightmap structure");
            using (new EditorGUI.DisabledScope(IsBusy || _geologyBlocked || _provider==null
                || EditorApplication.isPlayingOrWillChangePlaymode))
            {
                if (GeologyButton(StructureCurrent?"Rebuild structural analysis":"Analyse original heightmap"))
                    BuildGeologyStructure();
            }
            if (!string.IsNullOrEmpty(_geologyStructureError))
                EditorGUILayout.HelpBox(_geologyStructureError,MessageType.Warning);
            if (!StructureCurrent) return;
            DrawInspectorMetric("Samples",$"{_geologyStructure.Width} × {_geologyStructure.Depth}");
            DrawInspectorMetric("Spacing",$"{_geologyStructure.SpacingX:F0} × {_geologyStructure.SpacingZ:F0} m");
            GeologyCaption("Guide derived from the original terrain. Includes offshore source samples; not a land mask or inferred rock type.");
            if (_structureView==0)
            {
                for (var a=0;a<180;a+=30)
                    GeologySwatch(Color.HSVToRGB(a/180f,.75f,.9f),$"{a}° axial azimuth");
                GeologySwatch(new Color32(72,76,82,255),"Low coherence");
            }
            else
            {
                var relief=_structureView==2;
                GeologySwatch(StructureRamp(0d),relief?"0 m":"0");
                GeologySwatch(StructureRamp(.5d),relief?"100 m":"0.5");
                GeologySwatch(StructureRamp(1d),relief?"≥200 m":"1");
            }
            if (!_structureHasSample) return;
            var s=_structureSample;
            DrawInspectorMetric("World X, Z",$"{_structureX:F0}, {_structureZ:F0} m");
            DrawInspectorMetric("Azimuth",s.Coherence<.05d?"Undefined / weak":$"{s.Azimuth:F1}°");
            DrawInspectorMetric("Coherence",$"{s.Coherence:F3}");
            DrawInspectorMetric("Relief RMS",$"{s.Relief:F1} m");
            DrawInspectorMetric("Relative position",$"{s.Position:F1} m");
            DrawInspectorMetric("Mountain belt",$"{s.Belt:F3}");
            DrawInspectorMetric("Massif",$"{s.Massif:F3}");
            DrawInspectorMetric("Basin",$"{s.Basin:F3}");
        }
    }
}
