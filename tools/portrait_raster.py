"""Rasterize shipped premultiplied Spine art into a straight-alpha PNG.

Sample each attachment once per output pixel, then composite it once. Applying
straight-alpha blending to the shipped PMA colors darkens translucent edges;
blending each triangle separately also draws shared mesh edges twice.
"""
import cv2
import numpy as np


def draw_attachment(canvas, texture, vertices, uvs, triangles, color):
    height, width = canvas.shape[:2]
    x0, y0 = np.maximum(0, np.floor(vertices.min(axis=0)).astype(int))
    x1, y1 = np.minimum([width, height], np.ceil(vertices.max(axis=0)).astype(int))
    if x0 >= x1 or y0 >= y1:
        return
    # Pixel centers, with a single UV sample even on a shared triangle edge.
    yy, xx = np.mgrid[y0:y1, x0:x1].astype(np.float32)
    xx += .5
    yy += .5
    mapx = np.full(xx.shape, -1, np.float32)
    mapy = np.full(xx.shape, -1, np.float32)
    covered = np.zeros(xx.shape, bool)
    for ids in np.asarray(triangles).reshape(-1, 3):
        a, b, c = vertices[ids]
        determinant = (b[1]-c[1])*(a[0]-c[0])+(c[0]-b[0])*(a[1]-c[1])
        if abs(determinant) < 1e-9:
            continue
        wa = ((b[1]-c[1])*(xx-c[0])+(c[0]-b[0])*(yy-c[1]))/determinant
        wb = ((c[1]-a[1])*(xx-c[0])+(a[0]-c[0])*(yy-c[1]))/determinant
        wc = 1-wa-wb
        inside = (wa >= -1e-6) & (wb >= -1e-6) & (wc >= -1e-6)
        uv = uvs[ids]
        # UV coordinates address texel edges; OpenCV addresses texel centers.
        mapx[inside] = (wa*uv[0,0]+wb*uv[1,0]+wc*uv[2,0]-.5)[inside]
        mapy[inside] = (wa*uv[0,1]+wb*uv[1,1]+wc*uv[2,1]-.5)[inside]
        covered |= inside
    sampled = cv2.remap(texture, mapx, mapy, cv2.INTER_LINEAR)
    # Block-compressed source texels can contain small RGB errors at zero alpha.
    # Keep these ordinary painted images within the valid PMA range before
    # combining layers; otherwise unpremultiplication amplifies those errors.
    sampled[:,:,:3] = np.minimum(sampled[:,:,:3], sampled[:,:,3:4])
    sampled *= covered[:,:,None]
    sampled[:,:,:3] *= np.asarray(color[:3], np.float32)*color[3]
    sampled[:,:,3] *= color[3]
    old = canvas[y0:y1, x0:x1]
    old[:] = sampled + old*(1-sampled[:,:,3:4])


def straight_rgba(canvas):
    result = canvas.copy()
    np.divide(result[:,:,:3], result[:,:,3:4], out=result[:,:,:3],
              where=result[:,:,3:4] > 0)
    return np.rint(np.clip(result, 0, 1)*255).astype('uint8')
