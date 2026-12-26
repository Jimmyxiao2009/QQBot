#!/usr/bin/env python3
"""Static source checks only. This script never restores, compiles or executes project code."""
from pathlib import Path
import json
import re
import sys
import xml.etree.ElementTree as ET

try:
    import yaml
except ImportError:
    yaml = None

root = Path(__file__).resolve().parents[1]
errors = []
checked_xml = 0

for path in root.rglob("*"):
    if not path.is_file() or any(part in {".git", ".upstream", "bin", "obj", "artifacts"} for part in path.parts):
        continue
    if path.suffix in {".json", ".csproj", ".props", ".slnx", ".axaml", ".xaml", ".config"} or path.name == "global.json":
        try:
            ET.fromstring(path.read_text(encoding="utf-8-sig")) if path.suffix != ".json" else json.loads(path.read_text(encoding="utf-8-sig"))
            checked_xml += 1
        except Exception as exc:
            errors.append(f"{path.relative_to(root)}: invalid structured file: {exc}")
    if path.suffix in {".yml", ".yaml"} and yaml is not None:
        try:
            yaml.safe_load(path.read_text(encoding="utf-8-sig"))
        except Exception as exc:
            errors.append(f"{path.relative_to(root)}: invalid YAML: {exc}")
    if path.suffix == ".csproj":
        try:
            tree = ET.parse(path)
            for reference in tree.getroot().iter("ProjectReference"):
                target = (path.parent / reference.attrib["Include"].replace("\\", "/")).resolve()
                if not target.exists():
                    errors.append(f"{path.relative_to(root)}: missing project reference {target}")
        except ET.ParseError:
            pass

solution = root / "QQBot.slnx"
if solution.exists():
    for project in ET.parse(solution).getroot().iter("Project"):
        target = (root / project.attrib["Path"].replace("\\", "/")).resolve()
        if not target.exists():
            errors.append(f"QQBot.slnx: missing project {target}")

package_script = root / "scripts" / "package.sh"
if package_script.exists():
    package_text = package_script.read_text(encoding="utf-8")
    plist_start = package_text.find("<plist")
    plist_end = package_text.find("</plist>", plist_start)
    if plist_start < 0 or plist_end < 0:
        errors.append("scripts/package.sh: missing macOS Info.plist template")
    else:
        try:
            ET.fromstring(package_text[plist_start:plist_end + len("</plist>")])
        except ET.ParseError as exc:
            errors.append(f"scripts/package.sh: invalid macOS Info.plist: {exc}")

for path in (root / "src").rglob("*.cs"):
    text = path.read_text(encoding="utf-8-sig")
    for pattern in [r"Windows\.Storage", r"Windows\.UI", r"Windows\.Web\.Http", r"CoreDispatcher", r"ms-appdata", r"ServerCertificateCustomValidationCallback\s*=\s*[^=]"]:
        if re.search(pattern, text):
            errors.append(f"{path.relative_to(root)}: forbidden platform/API pattern {pattern}")

for path in root.rglob("*"):
    if path.is_file() and path.suffix in {".json", ".yml", ".yaml", ".md", ".cs", ".props", ".csproj"} and ".upstream" not in path.parts:
        text = path.read_text(encoding="utf-8-sig", errors="ignore")
        if re.search(r"-----BEGIN (?:RSA |EC |OPENSSH )?PRIVATE KEY-----", text):
            errors.append(f"{path.relative_to(root)}: private key material detected")

print(f"Static structured files checked: {checked_xml}")
if errors:
    print("\n".join(errors), file=sys.stderr)
    sys.exit(1)
print("Static source checks passed. No compilation or test execution was performed.")
