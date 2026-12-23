# /// script
# requires-python = ">=3.11"
# dependencies = ["numpy", "scipy", "pillow"]
# ///
"""Embed a CT-scanned object in a synthetic sediment block.

Writes block (uint16), labels (uint8: 0 sediment, 1 find, 2 transition zone) and distance (uint8:
distance to the find in 0.1 mm steps, capped at 20 mm, 0 only inside the find) as
MetaImage (.mhd + .raw) plus a MingRay .raw.ini, and a preview PNG with centre slices.

Usage:
  uv run make_block.py in/statue_leg_341x341x93_uint8.raw --spacing 1 1 4 --height-mm 400
  uv run make_block.py --synthetic --height-mm 75

--height-mm sets the size of the block, not of the scanned object: the find is scaled along with it.
"""
import argparse
import re
from pathlib import Path

import numpy as np
from PIL import Image
from scipy import ndimage as ndi

DISTANCE_STEP_MM = 0.1  # the shader assumes the same step, see ExcavationVolumeRendering.hlsl
DISTANCE_CAP_MM = 20
AIR_BORDER = 2  # voxels of value 0 around the block
DTYPES = {"uint8": np.uint8, "uint16": np.uint16, "int16": np.int16, "float32": np.float32}


def load_raw(path, dims, dtype):
    """Load a little-endian raw volume as float32 array[z][y][x]."""
    if dims is None:  # Open SciVis naming: name_WxHxD_type.raw
        m = re.search(r"_(\d+)x(\d+)x(\d+)_(\w+)\.raw$", path.name)
        if not m:
            raise SystemExit("Cannot read dimensions from file name; pass --dims and --dtype")
        dims, dtype = [int(v) for v in m.groups()[:3]], m.group(4)
    x, y, z = dims
    return np.fromfile(path, dtype=np.dtype(DTYPES[dtype]).newbyteorder("<")).reshape(z, y, x).astype(np.float32)


def synthetic_find(rng, n=96):
    """Corroded ring: torus with pitted surface, stands in for a metal find."""
    z, y, x = np.mgrid[:n, :n, :n].astype(np.float32) - n / 2
    ring = (np.sqrt(x**2 + y**2) - n * 0.3) ** 2 + (z * 1.5) ** 2 < (n * 0.08) ** 2
    pits = ndi.gaussian_filter(rng.random((n, n, n)).astype(np.float32), 1.5) > 0.53
    vol = ring & ~(pits & ~ndi.binary_erosion(ring, iterations=3))
    return ndi.gaussian_filter(vol.astype(np.float32), 0.8) * (0.8 + 0.2 * rng.random((n, n, n)))


def otsu(values):
    hist, edges = np.histogram(values, 256)
    centers = (edges[:-1] + edges[1:]) / 2
    w0 = np.cumsum(hist)
    w1 = w0[-1] - w0
    m0 = np.cumsum(hist * centers) / np.maximum(w0, 1)
    m1 = ((hist * centers).sum() - np.cumsum(hist * centers)) / np.maximum(w1, 1)
    return centers[np.argmax(w0 * w1 * (m0 - m1) ** 2)]


def find_mask(vol):
    """Largest connected component above the Otsu threshold, holes filled."""
    mask = ndi.binary_opening(vol > otsu(vol), iterations=1)
    labels, n = ndi.label(mask)
    if n == 0:
        raise SystemExit("No object found above threshold")
    largest = np.argmax(np.bincount(labels.ravel())[1:]) + 1
    return ndi.binary_fill_holes(labels == largest)


def smooth_noise(rng, shape, sigma):
    n = ndi.gaussian_filter(rng.standard_normal(shape).astype(np.float32), sigma)
    return n / (n.std() + 1e-6)


def build_block(vol, mask, args, rng):
    # Crop to the find and pad with margin on all sides
    sl = ndi.find_objects(mask.astype(np.uint8))[0]
    extent = max(s.stop - s.start for s in sl)  # same margin on every side, flat finds still get sediment above
    pad = [int(round(extent * args.margin)) + args.transition for _ in sl]
    vol = np.pad(vol[sl], [(p, p) for p in pad])
    mask = np.pad(mask[sl], [(p, p) for p in pad])
    shape = vol.shape

    find_lo = vol[mask].min()  # densities below are relative to the faintest find voxel
    # Sediment: horizontal layers along axis 0 with wavy boundaries, plus low-frequency noise
    depth = np.arange(shape[0], dtype=np.float32)[:, None, None] / shape[0]
    wave = 0.06 * smooth_noise(rng, (1, shape[1], shape[2]), max(shape) / 8)
    bounds = np.sort(rng.uniform(0.1, 0.9, args.layers - 1))
    layer = np.searchsorted(bounds, np.clip(depth + wave, 0, 1))
    layer_density = rng.uniform(0.3, 0.7, args.layers) * find_lo
    sediment = layer_density[layer]
    sediment = sediment + find_lo * (0.06 * smooth_noise(rng, shape, 4) + 0.03 * rng.standard_normal(shape))

    # Stones: dense ellipsoids away from the find, deliberately overlapping the find's density range
    dist = ndi.distance_transform_edt(~mask)
    for _ in range(args.stones):
        c = [rng.integers(0, s) for s in shape]
        r = rng.uniform(2, max(3, min(shape) / 10), 3)
        if dist[tuple(c)] < r.max() + args.transition + 2:
            continue
        zz, yy, xx = np.ogrid[: shape[0], : shape[1], : shape[2]]
        stone = ((zz - c[0]) / r[0]) ** 2 + ((yy - c[1]) / r[1]) ** 2 + ((xx - c[2]) / r[2]) ** 2 < 1
        sediment[stone] = rng.uniform(0.9, 1.2) * find_lo

    # Transition zone: corrosion halo, find density fading into sediment with speckle
    zone = (dist > 0) & (dist <= args.transition)
    alpha = np.clip(1 - dist / (args.transition + 1), 0, 1)
    speckle = rng.uniform(0.6, 1.0, shape).astype(np.float32)
    halo = alpha * find_lo * speckle + (1 - alpha) * sediment

    block = np.where(mask, vol, np.where(zone, halo, sediment))
    labels = np.where(mask, 1, np.where(zone, 2, 0)).astype(np.uint8)
    # Air border: gives the block's outer faces a gradient, so they are lit like the rest of the surface
    return np.pad(block, AIR_BORDER), np.pad(labels, AIR_BORDER)


def distance_field(find, voxel_mm):
    """Distance from each voxel centre to the nearest find voxel centre, in DISTANCE_STEP_MM."""
    mm = np.minimum(ndi.distance_transform_edt(~find, sampling=voxel_mm), DISTANCE_CAP_MM)
    steps = np.round(mm / DISTANCE_STEP_MM).astype(np.uint8)
    return np.where(find, 0, np.maximum(steps, 1)).astype(np.uint8)


def write_volume(stem, data, element_type, voxel_mm):
    z, y, x = data.shape
    data.tofile(stem.with_suffix(".raw"))
    stem.with_suffix(".mhd").write_text(
        "ObjectType = Image\nNDims = 3\nBinaryData = True\nBinaryDataByteOrderMSB = False\n"
        f"DimSize = {x} {y} {z}\nElementSpacing = {voxel_mm} {voxel_mm} {voxel_mm}\nElementType = {element_type}\n"
        f"ElementDataFile = {stem.name}.raw\n"
    )
    fmt = {"MET_USHORT": "uint16", "MET_UCHAR": "uint8"}[element_type]
    Path(str(stem) + ".raw.ini").write_text(f"dimx:{x}\ndimy:{y}\ndimz:{z}\nskip:0\nformat:{fmt}\n")


def header_size_mm(path):
    """Physical size (x, y, z) as a reader of the .mhd sees it: DimSize * ElementSpacing."""
    header = dict(line.split(" = ", 1) for line in path.read_text().splitlines())
    return np.array(header["DimSize"].split(), int) * np.array(header["ElementSpacing"].split(), float)


def write_preview(path, block, labels, distance):
    colors = np.array([[0, 0, 0], [255, 60, 60], [255, 200, 0]], np.uint8)
    tiles = []
    for axis in range(3):
        idx = block.shape[axis] // 2
        g = np.take(block, idx, axis) / 65535 * 255
        lab = colors[np.take(labels, idx, axis)]
        t = np.take(distance, idx, axis)[..., None] * DISTANCE_STEP_MM / DISTANCE_CAP_MM * 2  # red, yellow, green as in the shader
        dist = np.concatenate([np.clip(2 - t, 0, 1), np.clip(t, 0, 1), np.zeros_like(t)], -1) * 255
        tiles.append([np.repeat(g[..., None], 3, -1).astype(np.uint8), (0.5 * g[..., None] + 0.5 * lab).astype(np.uint8), dist.astype(np.uint8)])
    h = max(t[0].shape[0] for t in tiles)
    padded = [[np.pad(im, ((0, h - im.shape[0]), (0, 4), (0, 0))) for im in t] for t in tiles]
    Image.fromarray(np.vstack([np.hstack([t[i] for t in padded]) for i in range(3)])).save(path)


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("input", nargs="?", type=Path, help="raw volume (Open SciVis naming, or use --dims/--dtype)")
    ap.add_argument("--synthetic", action="store_true", help="use a generated corroded ring instead of input")
    ap.add_argument("--dims", type=int, nargs=3, metavar=("X", "Y", "Z"))
    ap.add_argument("--dtype", choices=DTYPES, default="uint8")
    ap.add_argument("--spacing", type=float, nargs=3, default=[1, 1, 1], metavar=("SX", "SY", "SZ"))
    ap.add_argument("--height-mm", type=float, default=400, help="block height (z) without the air border")
    ap.add_argument("--max-size", type=int, default=256, help="longest axis of the find after resampling")
    ap.add_argument("--margin", type=float, default=0.4, help="sediment around the find, fraction of its extent")
    ap.add_argument("--layers", type=int, default=4)
    ap.add_argument("--stones", type=int, default=15)
    ap.add_argument("--transition", type=int, default=3, help="transition zone width in voxels")
    ap.add_argument("--seed", type=int, default=0)
    ap.add_argument("--out", type=Path, default=Path(__file__).resolve().parents[2] / "Assets/_Excavation/TestData")
    ap.add_argument("--name", default=None, help="output base name (default: from input)")
    args = ap.parse_args()
    if not args.height_mm > 0:
        ap.error("--height-mm must be positive")
    rng = np.random.default_rng(args.seed)

    if args.synthetic:
        vol, name = synthetic_find(rng), args.name or "ring"
    elif args.input:
        vol = load_raw(args.input, args.dims, args.dtype)
        name = args.name or args.input.stem.split("_")[0]
        # Isotropic voxels, longest axis of the whole volume capped at max-size (MingRay has no spacing)
        sx, sy, sz = args.spacing
        phys = np.array(vol.shape) * [sz, sy, sx]
        vol = ndi.zoom(vol, phys / phys.max() * min(args.max_size, max(vol.shape)) / np.array(vol.shape), order=1)
    else:
        ap.error("pass an input file or --synthetic")

    vol = (vol - vol.min()) / (np.percentile(vol, 99.9) - vol.min() + 1e-6)
    mask = find_mask(vol)
    block, labels = build_block(vol, mask, args, rng)

    # Self-check: labels must be consistent with the inputs
    assert labels.shape == block.shape
    assert (labels == 1).sum() == mask.sum(), "find voxels lost while cropping"
    assert (labels == 2).any() and (labels == 0).any()

    args.out.mkdir(parents=True, exist_ok=True)
    block16 = (np.clip(block / np.percentile(block, 99.9), 0, 1) * 65535).astype(np.uint16)
    voxel_mm = round(args.height_mm / (block.shape[0] - 2 * AIR_BORDER), 6)
    write_volume(args.out / f"{name}_block", block16, "MET_USHORT", voxel_mm)
    write_volume(args.out / f"{name}_labels", labels, "MET_UCHAR", voxel_mm)
    distance = distance_field(labels == 1, voxel_mm)
    assert ((distance == 0) == (labels == 1)).all() and distance.max() <= DISTANCE_CAP_MM / DISTANCE_STEP_MM
    write_volume(args.out / f"{name}_distance", distance, "MET_UCHAR", voxel_mm)
    # Self-check: all headers must give the requested height once the air border is removed
    for part in ("block", "labels", "distance"):
        size_mm = header_size_mm(args.out / f"{name}_{part}.mhd")
        assert abs(size_mm[2] - 2 * AIR_BORDER * voxel_mm - args.height_mm) < 0.01, f"wrong size in {part} header: {size_mm}"
    write_preview(args.out / f"{name}_preview.png", block16, labels, distance)
    counts = np.bincount(labels.ravel(), minlength=3)
    print(f"{name}: {block.shape[2]}x{block.shape[1]}x{block.shape[0]} voxels, "
          f"sediment {counts[0]}, find {counts[1]}, transition {counts[2]} -> {args.out}")
    print(f"voxel {voxel_mm} mm, volume incl. air border {size_mm[0]:.1f} x {size_mm[1]:.1f} x {size_mm[2]:.1f} mm")


if __name__ == "__main__":
    main()
