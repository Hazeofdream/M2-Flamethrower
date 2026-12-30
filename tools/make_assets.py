"""Makes the files the client embeds: sounds as PCM, the HUD icon and the flame sheet.

Usage: python -P make_assets.py <project folder> <icon image>
Requires PyAV, numpy and Pillow.
"""
import os
import sys
import wave

import av
import numpy as np
from PIL import Image

# Whether it loops, and how loud its peak is. The parts of refuelling have to match each other.
SOUNDS = {"flame_front": (False, 0.89), "wpn_flmthwr_mn_flame": (True, 0.89), "flame_rear": (False, 0.89),
          "wpn_flmthwr_st_flame": (True, 0.89), "valve_open": (False, 0.89),
          "refuel_start": (False, 0.85), "refuel_loop": (True, 0.6), "refuel_end": (False, 0.85)}
FRAMES, FRAME = 64, 128  # the sheet is 8 x 8 frames


def sound(source, target, loop, peak):
    """Mono 16 bit, as the client places it in the world. Loops are cross-faded into their own start."""
    with av.open(source) as f:
        rate = f.streams.audio[0].rate
        data = np.concatenate([fr.to_ndarray().reshape(-1, fr.layout.nb_channels) if not fr.format.is_planar
                               else fr.to_ndarray().T for fr in f.decode(audio=0)]).astype(float)
    x = data.mean(1) / 32768
    x = x[np.argmax(np.abs(x) > 1e-3):]
    if loop:
        n = int(rate * 0.08)
        fade = np.sqrt(np.linspace(0, 1, n))
        x = np.concatenate([x[-n:] * fade[::-1] + x[:n] * fade, x[n:-n]])
    x *= peak / np.abs(x).max()
    with wave.open(target, "wb") as f:
        f.setparams((1, 2, rate, 0, "NONE", ""))
        f.writeframes((x * 32767).astype("<i2").tobytes())
    print(f"{os.path.basename(target)}: {len(x) / rate:.2f} s, {rate} Hz")


def icon(source, target):
    """White silhouette, its brightness moved to alpha and the empty border cut."""
    image = np.asarray(Image.open(source).convert("RGBA")).astype(float)
    alpha = image[..., :3].mean(2) * image[..., 3] / 255
    rows, columns = np.where(alpha.max(1) > 40)[0], np.where(alpha.max(0) > 40)[0]
    alpha = alpha[rows[0]:rows[-1] + 1, columns[0]:columns[-1] + 1]
    rgba = np.dstack([np.full_like(alpha, 255)] * 3 + [alpha]).astype(np.uint8)
    out = Image.fromarray(rgba, "RGBA")
    out = out.resize((out.width * 4, out.height * 4), Image.LANCZOS)
    out.save(target)
    print("icon", out.size)


def noise(rng, size, falloff=1.6):
    """Tiling cloudy noise around 0, about 1 strong."""
    k = np.hypot(*np.meshgrid(np.fft.fftfreq(size) * size, np.fft.fftfreq(size) * size))
    spectrum = np.fft.fft2(rng.standard_normal((size, size))) / np.maximum(k, 1.5) ** falloff
    spectrum[0, 0] = 0
    out = np.fft.ifft2(spectrum).real
    return out / out.std()


def flames(target):
    """A puff of burning fuel, from a small fluid simulation. Black background: it is drawn additively."""
    rng = np.random.default_rng(7)
    n, steps, dt = FRAME * 2, 5, 0.9
    y, x = np.mgrid[0:n, 0:n].astype(float)
    kx, ky = np.meshgrid(np.fft.fftfreq(n), np.fft.fftfreq(n))
    k2 = np.where((kx == 0) & (ky == 0), 1, kx ** 2 + ky ** 2)
    r = np.hypot(x - n / 2, y - n / 2) / n
    shape = noise(rng, n)
    fuel = np.clip((0.2 + 0.035 * shape - r) * 9, 0, 1) * np.clip(0.75 + 0.45 * noise(rng, n, 1.3), 0.1, 1.3)
    heat = fuel.copy()
    out = np.clip((0.3 - r) * 8, 0, 1) / np.maximum(r * n, 1)
    u = (x - n / 2) * out * 1.1 + noise(rng, n, 1.0) * 1.1
    v = (y - n / 2) * out * 1.1 + noise(rng, n, 1.0) * 1.1

    def carry(field, bx, by):
        x0, y0 = np.floor(bx).astype(int), np.floor(by).astype(int)
        fx, fy = bx - x0, by - y0
        x1, y1, x0, y0 = (x0 + 1) % n, (y0 + 1) % n, x0 % n, y0 % n
        return ((field[y0, x0] * (1 - fx) + field[y0, x1] * fx) * (1 - fy)
                + (field[y1, x0] * (1 - fx) + field[y1, x1] * fx) * fy)

    frames = []
    inside = np.clip((0.5 - r) * 20, 0, 1)
    edge = np.clip((0.5 - r) * 4.5, 0, 1)
    for frame in range(FRAMES):
        frames.append(heat * edge)
        for _ in range(steps):
            bx, by = x - u * dt, y - v * dt
            u, v, heat, fuel = (carry(f, bx, by) for f in (u, v, heat, fuel))
            fuel, heat = fuel * inside, heat * inside
            burnt = fuel * 0.012
            fuel -= burnt
            heat = np.clip((heat + burnt * 1.4) * 0.992 - 0.0012, 0, 1.4)
            curl = np.gradient(v, axis=1) - np.gradient(u, axis=0)
            gy, gx = np.gradient(np.abs(curl))
            size = np.hypot(gx, gy) + 1e-5
            u += 0.4 * gy / size * curl
            v += -0.4 * gx / size * curl - heat * 0.003
            fu, fv = np.fft.fft2(u * 0.996), np.fft.fft2(v * 0.996)
            # Burning gas expands, so the flow is not quite free of divergence.
            div = (kx * fu + ky * fv - np.fft.fft2(burnt * 5.5) / (2j * np.pi)) / k2
            u, v = np.fft.ifft2(fu - kx * div).real, np.fft.ifft2(fv - ky * div).real

    side = int(FRAMES ** 0.5)
    sheet = np.zeros((side * FRAME, side * FRAME, 4))
    for i, t in enumerate(frames):
        t = t.reshape(FRAME, 2, FRAME, 2).mean((1, 3)) * np.clip((FRAMES - 1 - i) / (FRAMES * 0.3), 0, 1) ** 0.7
        colour = np.dstack([np.clip(t * 1.9, 0, 1) ** 1.2, np.clip(t * 1.15 - 0.07, 0, 1) ** 1.5,
                            np.clip(t * 1.1 - 0.35, 0, 1) ** 2, np.clip(t * 2, 0, 1)])
        r0, c0 = divmod(i, side)
        sheet[r0 * FRAME:(r0 + 1) * FRAME, c0 * FRAME:(c0 + 1) * FRAME] = colour
    Image.fromarray((sheet * 255).astype(np.uint8), "RGBA").save(target)


def main():
    project, picture = sys.argv[1:3]
    out = os.path.join(project, "Client", "Resources")
    os.makedirs(out, exist_ok=True)
    for name, (loop, peak) in SOUNDS.items():
        sound(os.path.join(project, "assets", "sounds", name + ".wav"), os.path.join(out, name + ".wav"), loop, peak)
    icon(picture, os.path.join(out, "overheat.png"))
    flames(os.path.join(out, "flames.png"))


if __name__ == "__main__":
    main()
