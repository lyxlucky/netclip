#!/usr/bin/env python3
"""
Deterministic NetClip localization catalog updater and verifier.

Keeps zh-CN.json, en-US.json, and LKeys.cs synchronized with:
- UTF-8 without BOM and LF line endings
- Case-insensitive alphabetical key ordering (ordinal tie-break)
- Exact 1:1 key symmetry across zh-CN.json, en-US.json, and LKeys.cs

Examples:
  python scripts/sync_loc.py --check
  python scripts/sync_loc.py --set Editor.MoreFormatsBtn "更多格式" "More Formats"
  python scripts/sync_loc.py --from-json updates.json
"""

from __future__ import annotations

import argparse
import json
import pathlib
import re
import sys


REPO_ROOT = pathlib.Path(__file__).resolve().parent.parent
RES_DIR = REPO_ROOT / "src" / "NetClip.Core" / "Localization" / "Resources"
ZH_PATH = RES_DIR / "zh-CN.json"
EN_PATH = RES_DIR / "en-US.json"
LKEYS_PATH = REPO_ROOT / "src" / "NetClip.Core" / "Localization" / "LKeys.cs"

LKEY_CONST_RE = re.compile(r'public const string ([A-Za-z0-9_]+) = "([^"]+)";')


def sort_key(key: str) -> tuple[str, str]:
    return (key.lower(), key)


def load_json_ordered(path: pathlib.Path) -> dict[str, str]:
    return json.loads(path.read_text(encoding="utf-8"))


def write_json_ordered(path: pathlib.Path, data: dict[str, str]) -> None:
    ordered = {k: data[k] for k in sorted(data.keys(), key=sort_key)}
    with path.open("w", encoding="utf-8", newline="\n") as f:
        json.dump(ordered, f, ensure_ascii=False, indent=2)
        f.write("\n")


def key_to_const_name(key: str) -> str:
    return key.replace(".", "_")


def sync_lkeys(all_keys: list[str]) -> bool:
    text = LKEYS_PATH.read_text(encoding="utf-8")
    existing = {m.group(2): m.group(1) for m in LKEY_CONST_RE.finditer(text)}
    missing = [k for k in all_keys if k not in existing]
    if not missing:
        return False

    header_end = text.index("{") + 1
    body_end = text.rindex("}")
    lines = [line for line in text[header_end:body_end].splitlines() if line.strip()]

    entries: list[tuple[str, str]] = []
    for line in lines:
        m = LKEY_CONST_RE.search(line)
        if m:
            entries.append((m.group(2), f'    public const string {m.group(1)} = "{m.group(2)}";'))

    for key in missing:
        const_name = key_to_const_name(key)
        entries.append((key, f'    public const string {const_name} = "{key}";'))

    entries.sort(key=lambda item: sort_key(item[0]))
    rebuilt = text[:header_end] + "\n" + "\n".join(line for _, line in entries) + "\n}\n"
    with LKEYS_PATH.open("w", encoding="utf-8", newline="\n") as f:
        f.write(rebuilt)
    return True


def check_all() -> int:
    errors: list[str] = []
    for path in (ZH_PATH, EN_PATH, LKEYS_PATH):
        raw = path.read_bytes()
        if raw.startswith(b"\xef\xbb\xbf"):
            errors.append(f"{path.name}: UTF-8 BOM detected")
        if b"\r" in raw:
            errors.append(f"{path.name}: CRLF detected")

    zh = load_json_ordered(ZH_PATH)
    en = load_json_ordered(EN_PATH)
    zh_keys = list(zh.keys())
    en_keys = list(en.keys())

    if zh_keys != sorted(zh_keys, key=sort_key):
        errors.append("zh-CN.json: keys are not sorted case-insensitively")
    if en_keys != sorted(en_keys, key=sort_key):
        errors.append("en-US.json: keys are not sorted case-insensitively")

    only_zh = sorted(set(zh_keys) - set(en_keys))
    only_en = sorted(set(en_keys) - set(zh_keys))
    if only_zh:
        errors.append(f"Keys missing in en-US.json: {', '.join(only_zh[:10])}")
    if only_en:
        errors.append(f"Keys missing in zh-CN.json: {', '.join(only_en[:10])}")

    lkey_values = {m.group(2) for m in LKEY_CONST_RE.finditer(LKEYS_PATH.read_text(encoding="utf-8"))}
    missing_in_lkeys = sorted(set(zh_keys) - lkey_values)
    extra_in_lkeys = sorted(lkey_values - set(zh_keys))
    if missing_in_lkeys:
        errors.append(f"Keys missing in LKeys.cs: {', '.join(missing_in_lkeys[:10])}")
    if extra_in_lkeys:
        errors.append(f"Extra keys in LKeys.cs: {', '.join(extra_in_lkeys[:10])}")

    if errors:
        for err in errors:
            print(f"[ERROR] {err}", file=sys.stderr)
        return 1

    print(f"[OK] {len(zh_keys)} bilingual keys verified across zh-CN.json, en-US.json, and LKeys.cs.")
    return 0


def main() -> int:
    parser = argparse.ArgumentParser(description="Update or verify NetClip bilingual localization catalogs.")
    parser.add_argument("--check", action="store_true", help="Verify encoding, LF, key ordering, and 1:1 symmetry.")
    parser.add_argument(
        "--set",
        nargs=3,
        metavar=("KEY", "ZH", "EN"),
        action="append",
        default=[],
        help="Add or update a single localization key across zh-CN.json, en-US.json, and LKeys.cs.",
    )
    parser.add_argument(
        "--from-json",
        type=pathlib.Path,
        help='JSON file mapping keys to {"zh": "...", "en": "..."} entries.',
    )
    args = parser.parse_args()

    if args.check and not args.set and not args.from_json:
        return check_all()

    updates: dict[str, tuple[str, str]] = {}
    if args.from_json:
        payload = json.loads(args.from_json.read_text(encoding="utf-8"))
        for key, pair in payload.items():
            updates[key] = (pair["zh"], pair["en"])
    for key, zh_val, en_val in args.set:
        updates[key] = (zh_val, en_val)

    if not updates:
        parser.print_help()
        return 1

    zh = load_json_ordered(ZH_PATH)
    en = load_json_ordered(EN_PATH)
    for key, (zh_val, en_val) in updates.items():
        zh[key] = zh_val
        en[key] = en_val

    write_json_ordered(ZH_PATH, zh)
    write_json_ordered(EN_PATH, en)
    lkeys_updated = sync_lkeys(sorted(zh.keys(), key=sort_key))
    print(f"Updated {len(updates)} key(s) in zh-CN.json and en-US.json" + (" (+ LKeys.cs)" if lkeys_updated else "") + ".")
    return check_all()


if __name__ == "__main__":
    raise SystemExit(main())
