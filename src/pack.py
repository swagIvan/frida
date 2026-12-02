import shutil
import stat
import struct
from hashlib import file_digest
from pathlib import Path
from sys import argv
from zipfile import ZIP_DEFLATED, ZIP_STORED, ZipFile


app, assets, compiled_voice, licenses, installer, destination = map(Path, argv[1:])
root = Path(__file__).resolve().parent
payload = {"FridayAssistant.exe": app / "FridayAssistant.exe"}
private_files = {"settings.json", "cloud-speech.json", "reminders.json", ".env"}

for directory in ("model", "voice", "voice-natural"):
    for path in sorted((assets / directory).rglob("*")):
        if not path.is_file():
            continue
        relative = path.relative_to(assets)
        if relative.name.casefold() in private_files or "__pycache__" in relative.parts:
            continue
        if path.suffix.lower() in {".pyc", ".pyo", ".pdb", ".lnk"}:
            continue
        if relative.parts[:5] == ("voice-natural", "runtime", "Lib", "site-packages", "bin"):
            continue
        if not path.resolve().is_relative_to(assets.resolve()) or path.lstat().st_file_attributes & stat.FILE_ATTRIBUTE_REPARSE_POINT:
            raise ValueError(f"Unexpected link in runtime assets: {relative}")
        payload[relative.as_posix()] = path

for component in ("semantic", "media-control"):
    for path in sorted((app / component).rglob("*")):
        if path.is_file() and "__pycache__" not in path.parts and path.suffix.lower() not in {".pyc", ".pdb", ".lnk"}:
            if not path.resolve().is_relative_to((app / component).resolve()) or path.name.casefold() in private_files:
                raise ValueError("Unexpected file in " + component)
            payload[path.relative_to(app).as_posix()] = path

for name in ("piper.exe", "espeak-ng.dll", "onnxruntime.dll", "onnxruntime_providers_shared.dll", "piper_phonemize.dll"):
    payload[f"voice/{name}"] = compiled_voice / name
payload["voice-natural/worker.py"] = app / "voice-natural/worker.py"
for path in sorted(licenses.glob("*.txt")):
    payload[f"Licenses/{path.name}"] = path

guide = """Фрида 2.10.0 Portable · Windows x64

Запусти FridayAssistant.exe из этой папки. Рядом с ним должны оставаться папки model, voice, voice-natural и папки semantic, media-control и файл portable.mode.

Фрида использует локальное распознавание и голос из комплекта. Для режима с нейросетью укажи свой ключ Groq в настройках.

Режим нагрузки выбирается в настройках. Обычный режим держит модель готовой во время прослушивания. Экономные режимы распознают по нажатию клавиши или после обнаружения речи и выгружают голос через 5 секунд простоя.

Переносимая копия сохраняет свои команды, напоминания и настройки в папке Data. Чтобы перенести настройки на другой компьютер, закрой Фриду и скопируй всю папку. Если отдаёшь Фриду другому человеку, передай ему исходный установщик, чтобы не передать свои настройки.

Лицензии компонентов лежат в папках Licenses и voice-natural.
"""

required = {
    "FridayAssistant.exe", "model/am/final.mdl", "voice/piper.exe", "voice/ru_RU-irina-medium.onnx",
    "voice-natural/worker.py", "voice-natural/v5_6_ru.pt", "voice-natural/runtime/python.exe",
    "voice-natural/runtime/Lib/site-packages/torch/utils/data/__init__.py", "Licenses/Компоненты.txt", "semantic/e5.onnx", "semantic/references.npy", "semantic/tokenizer.json", "semantic/worker.py", "media-control/media.py"
}
missing = [name for name in required if name not in payload or not payload[name].is_file()]
if missing:
    raise FileNotFoundError(f"Missing runtime components: {missing}")

archive = root / "payload.zip"
with ZipFile(archive, "w", compression=ZIP_DEFLATED, compresslevel=4) as bundle:
    bundle.writestr("portable.mode", "Frida Portable\n")
    bundle.writestr("Как запустить.txt", guide.encode("utf-8-sig"))
    for archive_name, path in payload.items():
        compression = ZIP_STORED if archive_name == "FridayAssistant.exe" else ZIP_DEFLATED
        bundle.write(path, archive_name, compress_type=compression)

with ZipFile(archive) as bundle:
    if set(bundle.namelist()) != set(payload) | {"portable.mode", "Как запустить.txt"}:
        raise ValueError("Unexpected payload contents")
    if bad_entry := bundle.testzip():
        raise ValueError(f"Corrupted archive entry: {bad_entry}")
    print(f"Verified {len(bundle.infolist())} files; {sum(item.file_size for item in bundle.infolist())} unpacked bytes", flush=True)

temporary = destination.with_suffix(".exe.partial")
with temporary.open("wb") as output, installer.open("rb") as stub, archive.open("rb") as package:
    shutil.copyfileobj(stub, output)
    shutil.copyfileobj(package, output)
    package.seek(0)
    output.write(struct.pack("<q", archive.stat().st_size))
    output.write(file_digest(package, "sha256").digest())
    output.write(b"FRIDA-PORTABLE-1")
temporary.replace(destination)
print(f"Built {destination.name}; {destination.stat().st_size} bytes", flush=True)
