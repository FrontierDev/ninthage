"""Generate periodic RGBA cloud-noise slice atlases outside the repository."""

import argparse
import hashlib
import json
import os
from pathlib import Path
import platform
import tempfile

import numpy as np
import PIL
from PIL import Image


ROOT = Path(__file__).resolve().parents[2]
OUTPUT_NAMES = ("cloud_base.png", "cloud_detail.png", "cloud_noise_manifest.json")
FIELDS = {
    "gradient": ((4, 1731), (8, 1732), (16, 1733)),
    "base_worley": ((4, 1741), (8, 1742), (16, 1743)),
    "detail_worley": ((4, 1751), (8, 1752), (16, 1753)),
}


def gradient_table(period, seed):
    rng = np.random.Generator(np.random.PCG64(seed))
    gradients = rng.normal(size=(period, period, period, 3))
    lengths = np.linalg.norm(gradients, axis=-1, keepdims=True)
    zero = lengths[..., 0] == 0.0
    gradients[zero] = (1.0, 0.0, 0.0)
    lengths[zero] = 1.0
    return gradients / lengths


def worley_table(period, seed):
    rng = np.random.Generator(np.random.PCG64(seed))
    return rng.random((period, period, period, 3))


def gradient_noise(p, table):
    period = table.shape[0]
    v = np.asarray(p, dtype=np.float64) * period
    cell = np.floor(v).astype(np.int64)
    f = v - cell
    u = f * f * f * (f * (f * 6.0 - 15.0) + 10.0)
    corners = np.empty((2, 2, 2) + f.shape[:-1], dtype=np.float64)
    for x in range(2):
        for y in range(2):
            for z in range(2):
                offset = np.array((x, y, z))
                index = (cell + offset) % period
                gradient = table[index[..., 0], index[..., 1], index[..., 2]]
                corners[x, y, z] = np.sum(gradient * (f - offset), axis=-1)
    x_values = corners[0] + u[..., 0] * (corners[1] - corners[0])
    y_values = x_values[0] + u[..., 1] * (x_values[1] - x_values[0])
    value = y_values[0] + u[..., 2] * (y_values[1] - y_values[0])
    return np.clip(0.5 + 0.5 * value, 0.0, 1.0)


def worley_noise(p, table):
    period = table.shape[0]
    v = np.asarray(p, dtype=np.float64) * period
    cell = np.floor(v).astype(np.int64)
    f = v - cell
    minimum = np.full(f.shape[:-1], np.inf, dtype=np.float64)
    for x in range(-1, 2):
        for y in range(-1, 2):
            for z in range(-1, 2):
                offset = np.array((x, y, z))
                index = (cell + offset) % period
                feature = offset + table[index[..., 0], index[..., 1], index[..., 2]]
                distance = f - feature
                minimum = np.minimum(minimum, np.sum(distance * distance, axis=-1))
    return np.clip(1.0 - np.sqrt(minimum), 0.0, 1.0)


def build_atlas(size, columns, rows, gradients, cells, base):
    if size <= 0 or columns * rows != size:
        raise ValueError("Atlas dimensions must contain exactly one cell per slice")
    atlas = np.empty((rows * size, columns * size, 4), dtype=np.uint8)
    x, y = np.meshgrid((np.arange(size, dtype=np.float64) + 0.5) / size,
                       (np.arange(size, dtype=np.float64)[::-1] + 0.5) / size,
                       indexing="xy")
    for k in range(size):
        p = np.stack((x, y, np.full_like(x, (k + 0.5) / size)), axis=-1)
        rgba = np.empty((size, size, 4), dtype=np.float64)
        if base:
            rgba[..., 0] = (0.57 * gradient_noise(p, gradients[0])
                            + 0.28 * gradient_noise(p, gradients[1])
                            + 0.15 * gradient_noise(p, gradients[2]))
            for channel, table in enumerate(cells, 1):
                rgba[..., channel] = worley_noise(p, table)
        else:
            for channel, table in enumerate(cells):
                rgba[..., channel] = worley_noise(p, table)
            rgba[..., 3] = 1.0
        pixels = np.floor(np.clip(rgba, 0.0, 1.0) * 255.0 + 0.5).astype(np.uint8)
        col, row = k % columns, k // columns
        atlas[row * size:(row + 1) * size, col * size:(col + 1) * size] = pixels
    return atlas


def output_directory(path):
    destination = path.expanduser().resolve()
    if destination == ROOT or ROOT in destination.parents:
        raise ValueError(f"Output directory must be outside the repository: {destination}")
    destination.mkdir(parents=True, exist_ok=True)
    destination = destination.resolve()
    if destination == ROOT or ROOT in destination.parents:
        raise ValueError(f"Output directory must be outside the repository: {destination}")
    for name in OUTPUT_NAMES:
        target = destination / name
        if target.exists() or target.is_symlink():
            raise FileExistsError(f"Output already exists: {target}")
    return destination


def write_outputs(destination, base, detail):
    images = {"cloud_base.png": base, "cloud_detail.png": detail}
    manifest = {
        "algorithm_version": 1,
        "rng": "PCG64",
        "seeds_and_periods": FIELDS,
        "versions": {"python": platform.python_version(), "numpy": np.__version__,
                     "pillow": PIL.__version__},
        "images": {},
    }
    for name, pixels, size, columns, rows in (
        ("cloud_base.png", base, 128, 16, 8),
        ("cloud_detail.png", detail, 32, 8, 4),
    ):
        if pixels.shape != (rows * size, columns * size, 4) or pixels.dtype != np.uint8:
            raise ValueError(f"Unexpected dimensions or dtype for {name}: {pixels.shape}, {pixels.dtype}")
        manifest["images"][name] = {
            "slice_size": [size, size], "slices": size, "columns": columns, "rows": rows,
            "atlas_size": [columns * size, rows * size],
            "sha256_rgba_bytes": hashlib.sha256(pixels.tobytes(order="C")).hexdigest(),
        }

    temporary = []
    try:
        for name in OUTPUT_NAMES:
            with tempfile.NamedTemporaryFile(dir=destination, prefix=".cloud-noise-", delete=False) as file:
                temp_path = Path(file.name)
                temporary.append(temp_path)
                if name in images:
                    Image.fromarray(images[name], mode="RGBA").save(file, format="PNG")
                else:
                    file.write((json.dumps(manifest, indent=2) + "\n").encode("utf-8"))
        # Hard links publish complete files atomically and fail if a target appeared meanwhile.
        for name, temp_path in zip(OUTPUT_NAMES, temporary):
            os.link(temp_path, destination / name)
    finally:
        for temp_path in temporary:
            temp_path.unlink(missing_ok=True)
    return manifest


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output-dir", type=Path, required=True)
    args = parser.parse_args()
    try:
        destination = output_directory(args.output_dir)
        gradients = [gradient_table(*field) for field in FIELDS["gradient"]]
        base_cells = [worley_table(*field) for field in FIELDS["base_worley"]]
        detail_cells = [worley_table(*field) for field in FIELDS["detail_worley"]]
        base = build_atlas(128, 16, 8, gradients, base_cells, True)
        detail = build_atlas(32, 8, 4, (), detail_cells, False)
        manifest = write_outputs(destination, base, detail)
        for name, info in manifest["images"].items():
            print(f"{destination / name}: {info['atlas_size']}, RGBA SHA-256 {info['sha256_rgba_bytes']}")
    except (OSError, ValueError) as error:
        parser.exit(1, f"cloud noise generation failed: {error}\n")


if __name__ == "__main__":
    main()
