import hashlib, json, re, sys, zipfile
from pathlib import Path

root = Path(sys.argv[1] if len(sys.argv) > 1 else "dist/release")
errors = []
descriptor_path = root / "hyperhq-plugin.json"
if descriptor_path.stat().st_size > 256 * 1024:
    errors.append("hyperhq-plugin.json is over 256 KiB")
descriptor = json.loads(descriptor_path.read_text())
plugin = descriptor.get("plugin", {})
manifest = json.loads(Path("plugin/plugin.json").read_text())

if descriptor.get("schemaVersion") != 1:
    errors.append("schemaVersion must be 1")
if plugin != manifest:
    errors.append("descriptor plugin differs from plugin/plugin.json")
if not re.fullmatch(r"[a-z0-9_-]{1,128}", plugin.get("id", "")):
    errors.append("plugin id is not a valid HyperHQ id")
if not re.fullmatch(r"\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?", plugin.get("version", "")):
    errors.append("version is not semver")
if not re.fullmatch(r"https://github\.com/[^/]+/[^/]+", plugin.get("repository", "")):
    errors.append("repository must be an https GitHub root")

seen = set()
executables = plugin.get("executableProviders", {})
for package in descriptor.get("packages", []):
    target = (package["platform"], package["arch"])
    if target in seen:
        errors.append(f"duplicate target {target}")
    seen.add(target)
    if package["platform"] not in plugin.get("platforms", []):
        errors.append(f"{package['asset']}: platform not declared in plugin.json")
    path = root / package["asset"]
    if not path.exists():
        errors.append(f"{package['asset']}: missing")
        continue
    if path.stat().st_size > 512 * 1024 * 1024:
        errors.append(f"{package['asset']}: over 512 MiB")
    if hashlib.sha256(path.read_bytes()).hexdigest() != package["sha256"]:
        errors.append(f"{package['asset']}: sha256 mismatch")
    with zipfile.ZipFile(path) as archive:
        infos = archive.infolist()
        names = {i.filename for i in infos}
        if len(infos) > 4096:
            errors.append(f"{package['asset']}: too many entries")
        if sum(i.file_size for i in infos) > 1024 ** 3:
            errors.append(f"{package['asset']}: over 1 GiB uncompressed")
        if "plugin.json" not in names:
            errors.append(f"{package['asset']}: plugin.json is not at the zip root")
        elif json.loads(archive.read("plugin.json")) != plugin:
            errors.append(f"{package['asset']}: plugin.json differs from the descriptor")
        exe = executables.get(package["platform"])
        if exe not in names:
            errors.append(f"{package['asset']}: {exe} is not at the zip root")
        elif package["platform"] != "windows" and not (archive.getinfo(exe).external_attr >> 16) & 0o111:
            errors.append(f"{package['asset']}: {exe} is not executable")
        if any(n.startswith("/") or ".." in n.split("/") for n in names):
            errors.append(f"{package['asset']}: unsafe path")

extra = {p.name for p in root.iterdir()} - {"hyperhq-plugin.json"} - {p["asset"] for p in descriptor.get("packages", [])}
if extra:
    errors.append(f"unexpected files in release: {sorted(extra)}")

for error in errors:
    print(f"error: {error}")
if errors:
    sys.exit(1)
print(f"ok: {plugin['id']} {plugin['version']}, " + ", ".join(f"{p}-{a}" for p, a in sorted(seen)))
