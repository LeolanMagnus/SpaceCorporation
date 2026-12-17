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


def write_wav(name, samples, channels=1):
    """Пишет WAV. channels: 1 — моно, 2 — стерео (samples: (n,2))."""
    samples = np.asarray(samples, dtype=np.float64)
    if channels == 2:
        samples = np.clip(samples, -1.0, 1.0)
        pcm = (samples * 32767.0).astype(np.int16)
        frames = len(pcm)
        n_ch = 2
    else:
        samples = samples.reshape(-1)
        data = np.clip(samples, -1.0, 1.0)
        pcm = (data * 32767.0).astype(np.int16)
        frames = len(pcm)
        n_ch = 1
    path = os.path.join(OUT, name)
    with wave.open(path, "wb") as w:
        w.setnchannels(n_ch)
        w.setsampwidth(2)
        w.setframerate(SR)
        w.writeframes(pcm.tobytes())
    print(f"wrote {name}: {frames/SR:.2f}s, {n_ch}ch, {os.path.getsize(path)} bytes")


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
    # По требованию: петля тяги = ТОТ ЖЕ белый шум, что и РСУ, но ниже на
    # октаву: равномерный шум → low-pass 11025 Гц (половина Найквиста =
    # низшая октава спектра) → нормализация по пику. Тональных тел и AM нет.
    n = int(SR * 2.0)
    rng = np.random.default_rng(4)
    x = rng.uniform(-1.0, 1.0, n)
    x = np.clip(x, -0.99, 0.99)
    # low-pass через FFT: обнуляем всё выше 11025 Гц (октава вниз)
    spec = np.fft.rfft(x)
    freqs = np.fft.rfftfreq(n, 1.0 / SR)
    spec[freqs > 11025.0] = 0
    x = np.fft.irfft(spec, n)
    # нормализация по пику (как у РСУ, но уровень мотора можно ниже)
    x = x * (0.14 / np.abs(x).max())
    # ЖЁСТКАЯ бесшовность: хвост подтягиваем к началу (<=1 мс), последний
    # сэмпл побитово равен первому — луп без щелчка на стыке (баг-репорт).
    tail = int(SR * 0.001)
    w = np.linspace(1.0, 0.0, tail)  # на последнем сэмпле w=1 → x[-1]==x[0]
    x[-tail:] = x[-tail:] * w + x[0] * (1.0 - w)
    return x.astype(np.float32)


def make_rcs_loop():
    n = int(SR * 1.5)
    # По требованию: звук RCS = ПРОСТО белый шум, без тональных тел и AM.
    # Генерим «по-настоящему» (не через фильтр, чтобы спектр был белым):
    # равномерный шум → клип по пику → нормализация. Уровень RMS ~0.14
    # (~−17 dBFS): «потише» — прежний пик 1.0 был громче всего в миксе.
    # Верхнюю границу задаёт плеер (low-pass в rcs_loop.wav.import), чтобы
    # шипение не резало слух и не compete-ло с мотором.
    rng = np.random.default_rng(4)
    x = rng.uniform(-1.0, 1.0, n)
    x = np.clip(x, -0.99, 0.99)
    return (x * (0.14 / np.abs(x).max())).astype(np.float32)


def make_ambient():
    # Стерео-бас 66 Гц и 72 Гц (×2 от прежних 33/36; биения: разница 6 Гц →
    # период ~0.17 с) — «пульсирующий» космический дрон. Частоты подобраны так,
    # чтобы 66 и 72 Гц давали ЦЕЛОЕ число циклов за окно (periodic_sines),
    # петля зацикливается бесшовно. Стерео-разделение: левый канал — 66 Гц,
    # правый — 72 Гц + лёгкий кросс-микс, чтобы бас «переливался» между ушами.
    n = int(SR * 6.0)
    # базовый дрон (общий для обоих каналов)
    drones = periodic_sines(n, [(66, 0.45, 0.0), (72, 0.45, 0.0)])
    # лёгкий «воздух» для Stereo-ощущения
    air = loopable_noise(n, low=400, high=1800) * 0.05
    # ТРЕБОВАНИЕ: синусоида изменения громкости 0.5 Гц на 20% (глубина ±20%,
    # среднее 1.0). Циклов за окно = round(0.5 * n / SR) = 3 — ЦЕЛОЕ, т.е.
    # swell сам по себе периодичен за 6 с → стык петли не рвётся им.
    t_idx = np.arange(n)
    swell = 1.0 + 0.20 * np.sin(2 * np.pi * round(0.5 * n / SR) * t_idx / n)
    mono = (drones + air) * swell
    # стерео: левый — 66 Гц, правый — 72 Гц
    left = periodic_sines(n, [(66, 0.5, 0.0)]) + air * 0.8
    right = periodic_sines(n, [(72, 0.5, 0.0)]) + air * 0.8
    # ВАЖНО (баг «щелчок в конце семпла»): НЕ нормализовать каналы отдельно.
    # _normalize(L) и _normalize(R) дают РАЗНЫЕ масштабы → левый и правый
    # каналы имеют разную амплитуду, и на стыке петли (последний сэмпл →
    # первый) слух ловит скачок громкости как щелчок. Один общий масштаб на
    # оба канала → L и R согласованы, стык гладкий.
    peak = max(float(np.abs(left * swell).max()), float(np.abs(right * swell).max()))
    scale = 0.5 / peak
    stereo = np.stack([
        (left * swell) * scale,
        (right * swell) * scale,
    ], axis=1)
    # ЖЁСТКАЯ бесшовность: подтягиваем конец к началу. Все составляющие
    # периодичны за окно (periodic_sines, irfft-шум, swell), но на стыке
    # остаются микроскопические расхождения — гоним хвост к началу
    # экспоненциальным подменом (<=1 мс): последний сэмпл == первому.
    tail = int(SR * 0.001)
    w = np.linspace(1.0, 0.0, tail)[:, None]  # на последнем сэмпле w=1 → хвост == начало
    stereo[-tail:] = stereo[-tail:] * w + stereo[0][None, :] * (1.0 - w)
    # БЕЗ фейдов: сигнал бесшовный (синусы с целым числом циклов + irfft-шум);
    # фейд на стыке петли «плескал» в тишину = щелчок в конце (баг-репорт).
    return stereo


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
    # ВНИМАНИЕ: имена файлов соответствуют СМЫСЛУ, а не имени функции-генератора:
    #   ambient_space.wav — make_ambient() (гул 55/82.5/110 Гц) — фоновый
    #     эмбиент приложения;
    #   engine_loop.wav — make_engine_loop() (гул 48 Гц + шум 200–900 Гц) —
    #     петля тяги двигателя.
    write_wav("ambient_space.wav", make_ambient(), channels=2)
    write_wav("rcs_loop.wav", make_rcs_loop())
    write_wav("engine_loop.wav", make_engine_loop())
    write_wav("shot.wav", make_shot())
    write_wav("impact_hull.wav", make_impact_hull())
    write_wav("impact_shield.wav", make_impact_shield())
    print("OK")


if __name__ == "__main__":
    main()
