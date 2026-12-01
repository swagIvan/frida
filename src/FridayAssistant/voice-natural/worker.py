"""Local Silero speech worker. JSON over stdin/stdout; no network operations."""
import contextlib
import json
import os
from pathlib import Path
import re
import sys
import wave

sys.stdin.reconfigure(encoding="utf-8")
sys.stdout.reconfigure(encoding="utf-8", line_buffering=True)
sys.stderr.reconfigure(encoding="utf-8", line_buffering=True)

with contextlib.redirect_stdout(sys.stderr):
    import numpy as np
    import torch
    torch.set_num_threads(min(2, os.cpu_count() or 2))
    torch.set_num_interop_threads(1)
    torch.set_grad_enabled(False)
    # Let Python open the model so paths with Cyrillic work in Windows.
    model_stream = Path(__file__).with_name("v5_6_ru.pt").open("rb")
    model = torch.package.PackageImporter(model_stream).load_pickle("tts_models", "model")
    model.to(torch.device("cpu"))

RATE = 48000
PCM_PAUSE = bytes(RATE // 10 * 2)

def chunks(text, limit=350):
    current = ""
    for sentence in re.split(r"(?<=[.!?…])\s+", text.strip()):
        for word in sentence.split():
            if current and len(current) + len(word) + 1 > limit:
                yield current
                current = ""
            current = (current + " " + word).strip()
        if current and len(current) >= 110:
            yield current
            current = ""
    if current:
        yield current

def synthesize(text, output):
    if not text.strip():
        raise ValueError("Пустой текст для озвучивания")

    with wave.open(output, "wb") as stream:
        stream.setnchannels(1)
        stream.setsampwidth(2)
        stream.setframerate(RATE)
        for part in chunks(text):
            with contextlib.redirect_stdout(sys.stderr), torch.inference_mode():
                audio = model.apply_tts(text=part, speaker="xenia", sample_rate=RATE,
                                        put_accent=True, put_yo=True)
            samples = audio.detach().cpu().float().numpy()
            if not samples.size or not np.isfinite(samples).all():
                raise ValueError("Некорректный звуковой сигнал")
            peak = max(abs(float(samples.min())), abs(float(samples.max())))
            scale = 32767 * min(1, .97 / peak) if peak else 32767
            stream.writeframesraw((samples * scale).astype("<i2").tobytes())
            stream.writeframesraw(PCM_PAUSE)

print(json.dumps({"ready": True, "speaker": "xenia", "sample_rate": RATE}))
for line in sys.stdin:
    try:
        request = json.loads(line)
        synthesize(request["text"], request["output"])
        print(json.dumps({"ok": True}))
    except Exception as error:
        print(json.dumps({"ok": False, "error": str(error)}, ensure_ascii=False))
