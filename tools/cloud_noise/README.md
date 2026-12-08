# Offline cloud noise

This tool creates two periodic RGBA8 PNG slice atlases for review. It does not
import or change Unity assets. Use Python 3.11 and the pinned dependencies in a
separate virtual environment; do not install them globally. For example, from
the repository root on Windows:

```powershell
py -3.11 -m venv "$env:TEMP\ninthage-cloud-venv"
& "$env:TEMP\ninthage-cloud-venv\Scripts\python.exe" -m pip install -r tools/cloud_noise/requirements.txt
& "$env:TEMP\ninthage-cloud-venv\Scripts\python.exe" tools/cloud_noise/generate.py --output-dir "$env:TEMP\ninthage-cloud-output"
```

Choose an output directory outside the repository. Existing output filenames
are rejected, including if they appear during generation. Outputs are written
to temporary files and published without replacing existing files; if publishing
fails partway, remove or relocate the files created by that invocation before
retrying. The manifest records algorithm version, periods and seeds, dependency
versions, dimensions, and SHA-256 of row-major decoded RGBA bytes. With Python
3.11 and the pinned dependencies, identical inputs and algorithm version are
intended to yield identical decoded bytes. No gamma profile or premultiplication
is written to the PNGs.

## Data and layout

| Atlas | Slice grid | Volume | R | G | B | A |
| --- | --- | --- | --- | --- | --- | --- |
| `cloud_base.png` (2048 × 1024) | 16 × 8 | 128³ | Gradient fBm | Worley 4 | Worley 8 | Worley 16 |
| `cloud_detail.png` (256 × 128) | 8 × 4 | 32³ | Worley 4 | Worley 8 | Worley 16 | 1 |

Slice `k` occupies column `k % columns`, row `k // columns`, with rows
counted from the top of the PNG. In each slice, x increases left to right and
the top image row is the highest y voxel. Voxel coordinates are sampled at
`(index + 0.5) / N`; no endpoint slice is duplicated. Channels are quantized
as `floor(255 * clamp(value, 0, 1) + 0.5)` without per-channel or per-slice
normalization.

Each lattice uses its own NumPy PCG64 seed and float64 calculations. Periodic
gradient noise uses normalized normally distributed vectors on a wrapped
3D lattice, quintic interpolation of the eight corner dot products, then
`clamp(0.5 + 0.5 * value, 0, 1)`. Base R combines periods 4, 8 and 16 with
weights 0.57, 0.28 and 0.15 and seeds 1731, 1732 and 1733. Inverted Worley
noise uses one uniform feature point per wrapped cell, the closest among 27
neighboring cells, and `clamp(1 - distance, 0, 1)`. Base G/B/A use periods
4/8/16 and seeds 1741/1742/1743; detail R/G/B use periods 4/8/16 and seeds
1751/1752/1753. This is a 27-cell F1 approximation, not an unrestricted
nearest-neighbor search. No coverage, vertical profile, weather or lighting is
baked into the data.

## Owner review and import handoff

Review the atlas slices and manifest and independently approve both source
images. The owner then places copies at `Assets/Textures/Clouds/Cloud_Base.png`
and `Assets/Textures/Clouds/Cloud_Detail.png`, creating the folder and Unity
metadata through the owner-controlled import workflow. The generator must not
write there.

For each texture in Unity 6.3, use Default texture type, 3D shape, respectively
16 columns/8 rows and 8 columns/4 rows, sRGB off, alpha from input texture,
Alpha Is Transparency off, Repeat on all axes, Trilinear filtering, mipmaps on
without fading, streaming off if exposed, no compression, PC RGBA32 if
available, max size at least 2048, no NPOT rescale, read/write off, and no
mipmap limit where available. Confirm the resulting 128³ and 32³ RGBA8 UNorm
textures have full mip chains of 8 and 6 levels. Their nominal combined GPU
storage is about 9.29 MiB; actual allocation is not measured. Verify slice
adjacency and 3D continuity after import; a whole-axis reversal is acceptable
for this isotropic noise, but scrambled cells are not. If the importer cannot
provide the requested settings, record the actual format and dimensions and
stop before binding. Obtain the actual imported Texture3D object IDs by owner
inspection rather than assuming a Texture2D fileID. The owner supplies and
commits the approved PNGs and metadata before the dependent issue.
