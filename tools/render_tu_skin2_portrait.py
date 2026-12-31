"""Append the native General costume's right-facing Idle portrait.

The mesh input is sampled by the shipped Spine evaluator at Idle time zero.
The original two portrait rows are retained exactly. No artwork is generated
or repainted; this rasterizes the game's triangles and premultiplied atlas.
"""
import argparse
import json
from pathlib import Path

import numpy as np
from PIL import Image
from portrait_raster import draw_attachment, straight_rgba


def render(texture, mesh, previous, output):
    tex = np.asarray(Image.open(texture).convert('RGBA'), dtype=np.float32) / 255
    height, width = tex.shape[:2]
    canvas = np.zeros((256, 768, 4), np.float32)
    # Manually reviewed native face points right, unlike the old room portraits.
    for attachment in json.loads(Path(mesh).read_text()):
        vertices = np.asarray(attachment['v'], dtype=np.float32).reshape(-1, 2)
        vertices = vertices - np.array([0.03, 5.70])
        vertices[:, 0] = 384 + vertices[:, 0] * 440
        vertices[:, 1] = 128 - vertices[:, 1] * 440
        uv = np.asarray(attachment['uv'], dtype=np.float32).reshape(-1, 2)
        uv *= np.array([width, height], np.float32)
        draw_attachment(canvas, tex, vertices.astype(np.float32), uv,
                        attachment['tris'], attachment['color'])
    old = Image.open(previous).convert('RGBA')
    if old.size != (768, 512):
        raise ValueError('Expected the two previously reviewed Tu Kui portraits')
    atlas = Image.new('RGBA', (768, 768))
    atlas.paste(old, (0, 0))
    atlas.paste(Image.fromarray(straight_rgba(canvas)), (0, 512))
    if not np.array_equal(np.asarray(old), np.asarray(atlas)[:512]):
        raise ValueError('Original portrait pixels changed')
    atlas.save(output)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    for option in ('texture', 'mesh', 'previous', 'output'):
        parser.add_argument('--' + option, type=Path, required=True)
    render(**vars(parser.parse_args()))
