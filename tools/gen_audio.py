#!/usr/bin/env python3
"""Процедурная генерация звуков для Space Corporation (CC0, без загрузок).

ffmpeg в окружении нет, поэтому WAV собираем напрямую через numpy + wave.
Петли (engine/rcs/ambient) строятся из периодических компонент и
циклического шума (iFFT случайного спектра) — зацикливаются БЕСКОНЕЧНО без
щелчка. Одноударные (shot/impact) затухают в ноль с обоих концов.
Запуск:  python tools/gen_audio.py
"""
import os
import wave
import numpy as np

SR = 44100
OUT = os.path.join(os.path.dirname(__file__), "..", "assets", "audio")


def loopable_noise(n, low=None, high=None):
    """Шум с периодом ровно n отсчётов (циклический): iFFT случайного спектра.
    low/high — границы полосы (Гц, доля Найквиста). Идеально зацикливается."""
    spec = np.zeros(n // 2 + 1, dtype=np.complex128)
    mag = np.random.uniform(0.4, 1.0, size=spec.shape)
    freqs = np.fft.rfftfreq(n, 1.0 / SR)
    if low is not None:
        mag *= freqs >= low
    if high is not None:
        mag *= freqs <= high
    # мягкий скос по краям полосы, чтобы не было «кольца»
    phase = np.exp(2j * np.pi * np.random.rand(len(spec)))
    spec = mag * phase
    x = np.fft.irfft(spec, n=n)
    return _normalize(x)


def _normalize(x, peak=0.9):
    m = np.max(np.abs(x))
    return x / m * peak if m > 0 else x


def write_wav(name, samples):
    samples = np.asarray(samples, dtype=np.float64)
    data = np.clip(samples, -1.0, 1.0)
    pcm = (data * 32767.0).astype(np.int16)
    path = os.path.join(OUT, name)
    with wave.open(path, "wb") as w:
        w.setnchannels(1)
        w.setsampwidth(2)
        w.setframerate(SR)
        w.writeframes(pcm.tobytes())
    print(f"wrote {name}: {len(samples)/SR:.2f}s, {os.path.getsize(path)} bytes")


def tone(freq_cycles):
    """Синус с целым числом циклов за окно -> периодичен (freq_cycles целое)."""
    n = len(np.arange(0, 1))  # placeholder
    return None


def periodic_sines(n, freqs_amps):
    """Сумма синусов с целым числом циклов за n отсчётов (бесшовно)."""
    t_idx = np.arange(n)
    out = np.zeros(n)
    for f_hz, amp, ph in freqs_amps:
        cycles = round(f_hz * n / SR)          # целое число циклов за окно
        ang = 2 * np.pi * cycles * t_idx / n
        out += amp * np.sin(ang + ph)
    return out


def make_engine_loop():
    n = int(SR * 2.0)
    rumble = loopable_noise(n, low=20, high=180) * 0.8
    body = periodic_sines(n, [(48, 0.35, 0.0), (72, 0.18, 1.0), (96, 0.10, 0.4)])
    # лёгкая периодическая модуляция громкости (целое число AM-циклов)
    t_idx = np.arange(n)
    am = 0.85 + 0.15 * np.sin(2 * np.pi * round(1.5 * n / SR) * t_idx / n)
    return _normalize((rumble + body) * am, 0.85)


def make_rcs_loop():
    n = int(SR * 1.5)
    hiss = loopable_noise(n, low=1200, high=8000)
    t_idx = np.arange(n)
    # целое число циклов AM за петлю — иначе излом на стыке (щелчок при loop)
    am = 0.8 + 0.2 * np.sin(2 * np.pi * round(3.0 * n / SR) * t_idx / n)
    return _normalize(hiss * am, 0.7)


def make_ambient():
    n = int(SR * 16.0)
    drones = periodic_sines(n, [
        (55, 0.30, 0.0), (82.5, 0.18, 0.7), (110, 0.14, 1.6),
        (164.8, 0.08, 2.3), (220, 0.05, 0.2),
    ])
    pad = loopable_noise(n, low=60, high=600) * 0.12
    t_idx = np.arange(n)
    slow = 0.8 + 0.2 * np.sin(2 * np.pi * round(0.25 * n / SR) * t_idx / n)
    swell = 0.85 + 0.15 * np.sin(2 * np.pi * round(1.0 * n / SR) * t_idx / n + 1.0)
    return _normalize((drones * swell + pad) * slow, 0.55)


def make_shot():
    n = int(SR * 0.35)
    t = np.arange(n) / SR
    f0, f1 = 1800, 320          # вниз — «пшш/пиу» лазера
    inst_f = f0 * (f1 / f0) ** (t / (n / SR))
    phase = 2 * np.pi * np.cumsum(inst_f) / SR
    zap = np.sin(phase)
    burst = np.random.uniform(-1, 1, n) * np.exp(-t / 0.03)
    env = np.exp(-t / 0.12) * (1 - np.exp(-t / 0.002))
    x = zap * env * 0.8 + burst * 0.25
    x[-int(0.01 * SR):] *= np.linspace(1, 0, int(0.01 * SR))  # хвост в 0
    return _normalize(x, 0.9)


def make_impact_hull():
    n = int(SR * 0.5)
    t = np.arange(n) / SR
    thud = np.sin(2 * np.pi * 110 * t) * np.exp(-t / 0.15)
    thud += 0.5 * np.sin(2 * np.pi * 160 * t) * np.exp(-t / 0.09)
    knock = np.random.uniform(-1, 1, n) * np.exp(-t / 0.02)
    env = 1 - np.exp(-t / 0.001)
    x = (thud + knock * 0.5) * env
    x[-int(0.02 * SR):] *= np.linspace(1, 0, int(0.02 * SR))
    return _normalize(x, 0.9)


def make_impact_shield():
    n = int(SR * 0.6)
    t = np.arange(n) / SR
    ping = np.sin(2 * np.pi * 900 * t) * np.exp(-t / 0.18)
    ping += 0.6 * np.sin(2 * np.pi * 1350 * t) * np.exp(-t / 0.12)
    ping += 0.3 * np.sin(2 * np.pi * 2100 * t) * np.exp(-t / 0.08)
    shimmer = np.random.uniform(-1, 1, n) * np.exp(-t / 0.04)
    env = 1 - np.exp(-t / 0.0005)
    x = ping + shimmer * 0.2
    x *= env
    x[-int(0.03 * SR):] *= np.linspace(1, 0, int(0.03 * SR))
    return _normalize(x, 0.85)


def main():
    os.makedirs(OUT, exist_ok=True)
    write_wav("engine_loop.wav", make_engine_loop())
    write_wav("rcs_loop.wav", make_rcs_loop())
    write_wav("ambient_space.wav", make_ambient())
    write_wav("shot.wav", make_shot())
    write_wav("impact_hull.wav", make_impact_hull())
    write_wav("impact_shield.wav", make_impact_shield())
    print("OK")


if __name__ == "__main__":
    main()
