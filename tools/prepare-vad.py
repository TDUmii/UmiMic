"""Create a compact, version-pinned 16 kHz Silero VAD resource for the Windows app.

Only this optional regeneration step uses Python and PyTorch. The app itself evaluates
the extracted weights with managed SIMD and needs no Python or network connection.
"""
from pathlib import Path
import hashlib
import urllib.request
import numpy as np
import torch
import struct

ROOT = Path(__file__).resolve().parents[1]
REVISION = "446da2ad95fc90d67a3b12e12ea3f5410b9b3ec4"
EXPECTED = "07b3e9d41c520f59db3ca3f38fb944eb87e641bc3108ba14254f062b3fd9b24a"
RAW = f"https://raw.githubusercontent.com/snakers4/silero-vad/{REVISION}/"
CACHE = ROOT / "build" / "upstream"
CACHE.mkdir(exist_ok=True, parents=True)
source = CACHE / "silero-silero_vad.jit"
if not source.is_file():
    urllib.request.urlretrieve(RAW + "src/silero_vad/data/silero_vad.jit", source)
if hashlib.sha256(source.read_bytes()).hexdigest() != EXPECTED:
    raise RuntimeError("Unexpected Silero VAD model checksum")
torch.set_num_threads(1)
module = torch.jit.load(str(source), map_location="cpu").eval()
net = module._model
params = {k: v.detach().cpu().numpy().astype("<f4") for k,v in net.state_dict().items()}
print("log-magnitude", net.log_stft, net.log_stft_scale, "context", net.context_size_samples, "hop", net.stft.hop_length)
assert net.context_size_samples == 64 and net.stft.hop_length == 128
dest = ROOT / "assets" / "silero-16k.bin"
with dest.open("wb") as f:
    f.write(b"UMSVAD01")
    f.write(struct.pack("<f",float(net.log_stft_scale if net.log_stft else 0)))
    def write(x):
        assert np.isfinite(x).all()
        f.write(np.ascontiguousarray(x, dtype="<f4").tobytes())
    write(params["stft.forward_basis_buffer"])
    for i in range(4):
        prefix = f"encoder.{i}.reparam_conv."
        # Align each tap's input vector with the time-major layout in the C# loop.
        write(params[prefix+"weight"].transpose(0,2,1))
        write(params[prefix+"bias"])
    for name in ["weight_ih","weight_hh","bias_ih","bias_hh"]:
        write(params["decoder.rnn."+name])
    write(params["decoder.decoder.2.weight"])
    write(params["decoder.decoder.2.bias"])
print("resource", dest.stat().st_size, hashlib.sha256(dest.read_bytes()).hexdigest())
# Reference predictions cover the entire network, including context and state.
module.reset_states()
phase=np.arange(512*24,dtype=np.float64)
wave=(.06*np.sin(2*np.pi*(155*phase/16000+145*phase*phase/(16000*16000)))+
      .021*np.sin(2*np.pi*623*phase/16000)+.014*np.cos(2*np.pi*967*phase/16000))
wave[:1024]=0; wave[7800:9050]=0
data=torch.from_numpy(wave.astype(np.float32)).reshape(-1,512)
with torch.no_grad():
    print("reference", ",".join(f"{module(row,16000).item():.8f}f" for row in data))
