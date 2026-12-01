"""Local, one-shot E5 inference. Input is a JSON string on stdin, output is an intent ID."""
import json
from pathlib import Path
import sys
root = Path(__file__).resolve().parent
sys.path.insert(0, str(root / "lib"))
import numpy as np
import onnxruntime as ort
from tokenizers import Tokenizer

examples = {
    "pause": ["приостанови проигрывание песни", "останови музыку на время", "поставь трек на паузу", "прерви музыку", "прерви проигрывание", "прерви воспроизведение"],
    "play": ["возобнови воспроизведение", "продолжай играть музыку", "сними песню с паузы", "возобнови проигрывание"],
    "up": ["увеличь уровень звука", "прибавь громкости", "пусть играет погромче", "сделай музыку немного громче"],
    "down": ["уменьши уровень звука", "убавь громкости", "пусть играет потише", "сделай звук музыки немного тише", "приглуши звучание композиции"],
    "other": ["мне нравится эта песня", "какая музыка играет", "расскажи про музыку", "воспроизведение сломалось"],
}
options = ort.SessionOptions()
options.intra_op_num_threads = 2
options.inter_op_num_threads = 1
options.enable_cpu_mem_arena = False
options.graph_optimization_level = ort.GraphOptimizationLevel.ORT_ENABLE_BASIC
session = ort.InferenceSession(str(root / "e5.onnx"), options, providers=["CPUExecutionProvider"])
tokenizer = Tokenizer.from_file(str(root / "tokenizer.json"))
tokenizer.enable_truncation(max_length=64)

def encode(text):
    ids = np.array([tokenizer.encode("query: " + text).ids], dtype=np.int64)
    feed = {"input_ids":ids, "attention_mask":np.ones_like(ids), "token_type_ids":np.zeros_like(ids)}
    features = session.run(None, {i.name: feed[i.name] for i in session.get_inputs()})[0].mean(axis=1)[0]
    return features / np.linalg.norm(features)

def classify(text, candidate):
    scores = np.load(root / "references.npy") @ encode(text)
    start = 0
    ranked = {}
    for label, phrases in examples.items():
        end = start + len(phrases)
        ranked[label] = float(scores[start:end].max())
        start = end
    other = ranked.pop("other")
    if candidate == "auto":
        (score, label), (second, _) = sorted(
            ((score, label) for label, score in ranked.items()), reverse=True
        )[:2]
        if score < .89 or other >= score:
            return "other"
        return label if score - max(second, other) >= .020 else "clarify"

    score = ranked.pop(candidate)
    if score < .86:
        return "other"
    if score - other < .012 or max(ranked.values()) - score > .025:
        return "clarify"
    return candidate


if "--prepare" in sys.argv:
    np.save(root / "references.npy", np.stack([encode(s) for phrases in examples.values() for s in phrases]))
else:
    for line in sys.stdin.buffer:
        print(classify(json.loads(line), sys.argv[1]), flush=True)

