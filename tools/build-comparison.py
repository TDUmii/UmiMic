"""Make both offline demos using public speech, wind and typing samples only.

The audio is passed through the same offline 48 kHz engine as tests/UmiMic.Check.
No microphone, network or private profile is accessed by this script.
"""
from pathlib import Path
from scipy.io import wavfile
from scipy import signal
import base64
import hashlib
import io
import json
import struct
import subprocess
import warnings

import numpy as np

ROOT = Path(__file__).resolve().parents[1]
QUALITY = ROOT / "build/quality"
OUTPUT = ROOT / "release/Nghe-thu-Umi-Mic.html"
CHECK = ROOT / "tests/UmiMic.Check/bin/Release/net8.0-windows/win-x64/UmiMic.Check.exe"
RATE, GAIN = 48000, 373
PUBLIC_AUDIO = {
    "speech/vi-09-10467396475561744099.wav": "7a4010a100c152fe15bf10de35b448a5160990cc1edf71a6dee964d744cd294b",
    "esc/3-117504-A-16.wav": "e8870d76a3bb29b43606231859c1b75ffc6dfaded319944028d122993470669e",
    "esc/3-125548-A-32.wav": "786c0ab915c44c716dd70971fc8f80f0cc501164423095e3e5c97929b3796f7d",
}

def read(relative):
    # Refuse to embed anything except the three credited, public recordings.
    data = (QUALITY / relative).read_bytes()
    if hashlib.sha256(data).hexdigest() != PUBLIC_AUDIO[relative]:
        raise ValueError(f"Unexpected audio for {relative}")
    with warnings.catch_warnings():
        warnings.simplefilter('ignore', wavfile.WavFileWarning)
        sr, pcm = wavfile.read(io.BytesIO(data))
    if pcm.dtype == np.int16:
        pcm = pcm.astype(float) / 32768
    if pcm.ndim == 2:
        pcm = pcm.mean(1)
    return signal.resample_poly(pcm.astype(float), RATE, sr)

def rms(x):
    return float(np.sqrt(np.mean(x.astype(float)**2)))

def target(x, db):
    return x * 10**(db/20) / max(1e-10, rms(x))

def render(mix):
    if len(mix) % 480:
        raise ValueError("Audio must contain complete 10 ms blocks")
    pcm = mix.astype('<f4').tobytes()
    data = b''
    for gain in (-GAIN, GAIN):
        data += struct.pack('<ii', len(mix)//480, gain) + pcm
    data += struct.pack('<i', 0)
    out = subprocess.run([str(CHECK), 'offline'], input=data, stdout=subprocess.PIPE, check=True).stdout
    results = np.frombuffer(out, dtype='<f4').reshape(2, -1)
    assert results.shape[1] == len(mix) + len(mix)//480
    assert np.isfinite(results).all()
    return tuple(a[:len(mix)] for a in results)

def encoded(x):
    stream = io.BytesIO()
    wavfile.write(stream, 24000, np.rint(np.clip(signal.resample_poly(x, 1, 2), -1, 1) * 32767).astype('<i2'))
    return base64.b64encode(stream.getvalue()).decode('ascii')

def bars(y):
    return [round(float(np.max(np.abs(seg))), 5) for seg in np.array_split(y, 160)]

def write_page(template, destination, tracks):
    assert len(set(map(len, tracks))) == 1 and all(np.isfinite(y).all() for y in tracks)
    # Common playback trim. Never normalize a recording independently.
    peak = max(float(np.max(abs(y))) for y in tracks)
    trim = min(1.0, .62 / peak)
    payload = dict(samples=[encoded(y * trim) for y in tracks], shapes=[bars(y) for y in tracks],
                   duration=len(tracks[0])/RATE, gain=GAIN)
    page = (ROOT / 'tools' / template).read_text(encoding='utf8')
    for key, name in [('__PLAYER__','listening-player.js'), ('__STYLES__','listening-player.css')]:
        assert page.count(key) == 1
        page = page.replace(key, (ROOT / 'tools' / name).read_text(encoding='utf8'))
    assert page.count('__SAMPLES__') == 1
    destination.parent.mkdir(exist_ok=True)
    destination.write_text(page.replace('__SAMPLES__', json.dumps(payload,separators=(',',':'))),encoding='utf8')
    print('Offline page', destination.name, len(tracks), 'tracks', destination.stat().st_size)

def make_tones(original):
    x = target(original[:len(original)//480*480], -37.5)
    header = struct.pack('<ii', len(x)//480, GAIN)
    data = header + x.astype('<f4').tobytes() + struct.pack('<i', 0)
    tracks = []
    for mode, strength in [('Natural',0)] + [(m,s) for m in ('Warm','Deep') for s in (25,50,75,100)]:
        raw = subprocess.run([str(CHECK), 'offline', mode, str(strength)],input=data,
                             stdout=subprocess.PIPE,check=True).stdout
        values = np.frombuffer(raw, dtype='<f4')
        assert len(values) == len(x)+len(x)//480 and np.isfinite(values).all()
        y = values[:len(x)]
        assert np.max(abs(y)) <= .8401 and rms(y) > .01
        assert all(not np.array_equal(y, other) for other in tracks)
        tracks.append(y)
    write_page('tones.html', OUTPUT.with_name('Nghe-thu-chat-giong.html'), tracks)

speech = read('speech/vi-09-10467396475561744099.wav')
make_tones(speech)
speech = np.pad(speech[:len(speech)//480*480], (RATE, int(.7*RATE)))
speech = target(speech, -36.5)
length = len(speech)
wind = read('esc/3-117504-A-16.wav')
keys = read('esc/3-125548-A-32.wav')
# A reverse tail join avoids a hard splice between the two halves of the wind sample.
wind = np.resize(np.concatenate([wind, wind[::-1]]), length)
keys = np.resize(keys, length)
t = np.arange(length) / RATE
envelope = .28 + .55*np.cos(2*np.pi*t*.31)**2 + .25*np.cos(2*np.pi*t*.17)**6
turbulence = signal.sosfilt(signal.butter(3, 136, fs=RATE, output='sos'),
                            np.random.default_rng(8601).normal(size=length))
air = target(wind*envelope, -44) + target(turbulence*envelope, -43)
keys = target(keys * (.28 + .72*np.cos(t*1.45)**4), -49)
mix = speech + air + keys
fade = np.clip(np.minimum(t, t[-1]-t) / .045, 0, 1)
mix *= fade
assert np.max(abs(mix)) < .75
a, b = render(mix)
silence = (t > .25) & (t < 1.36) | ((t > 8.95) & (t < 9.98))
voice = (t > 1.87) & (t < 5.3) | ((t > 6.5) & (t < 8.35))
compare = lambda u,v: float(20*np.log10(max(rms(u),1e-11)/max(rms(v),1e-11)))
print('A/B seconds, gain, peak:', length/RATE, GAIN, np.max(abs(a)),np.max(abs(b)))
print('Pause change dB, voice-window change dB:',compare(b[silence],a[silence]),compare(b[voice],a[voice]))
assert compare(b[silence],a[silence]) < -20 and compare(b[voice],a[voice]) > -7
write_page('comparison.html', OUTPUT, (a, b))
