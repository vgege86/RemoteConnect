"""Reúne el permiso adicional de la licencia y las licencias de lo que va dentro del programa: notices.py <salida.txt>

Hay que llamarlo después de «dotnet publish», que deja en project.assets.json los paquetes usados. Falla si no encuentra
la licencia de alguno: entonces hay que copiarla de su repositorio en packaging/licenses, con el nombre del paquete.
"""
import json
import pathlib
import re
import sys

root = pathlib.Path(__file__).resolve().parent.parent
assets = json.loads((root / "src/RemoteConnect/obj/project.assets.json").read_text(encoding="utf-8-sig"))
folders = [pathlib.Path(f) for f in assets["packageFolders"]]
ours = {f.stem.lower(): f for f in (root / "packaging/licenses").glob("*.txt")}


def read(file):
    return file.read_text(encoding="utf-8-sig", errors="replace").replace("\r\n", "\n").strip("\n")


def license_texts(name, version):
    folder = next(f for f in (p / name.lower() / version.lower() for p in folders) if f.exists())
    texts = [read(f) for f in sorted(folder.iterdir()) if re.match(r"(licen[sc]e|third-party-notices|copying)", f.name, re.I)]
    # Avalonia.Desktop usa el texto de Avalonia si no hay uno con su nombre completo.
    parts = name.lower().split(".")
    for count in range(len(parts), 0, -1):
        if (key := ".".join(parts[:count])) in ours:
            texts.append(read(ours[key]))
            break
    if name.startswith("Microsoft.Extensions.") and not any("Permission is hereby granted" in t[:1500] for t in texts):
        texts += license_texts(*runtime)
    return texts


target = next(packages for key, packages in assets["targets"].items() if "/" in key)
used = [
    tuple(key.split("/")) for key, package in target.items()
    if package["type"] == "package"
    and any(not f.endswith("_._") for group in ("runtime", "native") for f in package.get(group, {}))
]
packs = [
    (d["name"], d["version"].strip("[]").split(",")[0]) for f in assets["project"]["frameworks"].values()
    for d in f.get("downloadDependencies", []) if re.match(r"Microsoft\.(NETCore|WindowsDesktop)\.App\.Runtime\.", d["name"])
]
if not packs:
    sys.exit("No está .NET entre los paquetes: llámalo después de publicar con --self-contained")
runtime = next(p for p in packs if p[0].startswith("Microsoft.NETCore."))

by_text, missing = {}, []
for name, version in sorted(set(used + packs), key=lambda p: p[0].lower()):
    texts = license_texts(name, version)
    if not texts:
        missing.append(name)
    for text in texts:
        by_text.setdefault(text, []).append(f"{name} {version}")
if missing:
    sys.exit("Falta la licencia de: " + ", ".join(missing))

line = "=" * 100
sections = [f"{line}\n" + "\n".join(names) + f"\n{line}\n\n{text}\n" for text, names in by_text.items()]
permission = read(root / "LICENSE-EXCEPTION.txt")
intro = f"{permission}\n\n\nRemoteConnect incluye los componentes de otros autores que se indican aquí, cada uno con su propia licencia.\n"
pathlib.Path(sys.argv[1]).write_text("\n".join([intro, *sections]), encoding="utf-8", newline="\n")
print(f"{len(used) + len(packs)} componentes, {len(by_text)} textos")
