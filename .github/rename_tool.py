import re
import sys
from pathlib import Path

root = Path(sys.argv[1]).resolve()
old_en = "Clear" + "Lens"
old_cn = chr(0x6e05) + chr(0x955c)

src_root = root / "src"
old_src = src_root / old_en
new_src = src_root / "Maxxing"
if old_src.exists() and old_src.resolve() != new_src.resolve():
    old_src.rename(new_src)

old_proj = new_src / (old_en + ".csproj")
if old_proj.exists():
    old_proj.rename(new_src / "Maxxing.csproj")

text_exts = {
    ".cs", ".xaml", ".csproj", ".manifest", ".md", ".yml", ".yaml",
    ".json", ".txt", ".ps1", ".py", ".props", ".targets", ".sh",
}
changed = 0

def patch_text(text: str) -> str:
    original = text
    text = re.sub(re.escape(old_en), "Maxxing", text, flags=re.IGNORECASE)
    text = text.replace(old_cn, "Maxxing")

    text = re.sub(
        r"\n    static Storage\(\)\n    \{\n#if !DEV_EDITION.*?\n    \}\n    private static readonly JsonSerializerOptions",
        "\n    private static readonly JsonSerializerOptions",
        text,
        count=1,
        flags=re.S,
    )

    text = re.sub(
        r"    /// <summary>是否是迈新自己的可执行文件.*?</summary>\n"
        r"    public static bool IsSelfAppName\(string\? name\)\n    \{.*?\n    \}",
        "    /// <summary>是否是迈新自己的可执行文件（含开发版）。</summary>\n"
        "    public static bool IsSelfAppName(string? name)\n"
        "    {\n"
        "        var n = NormalizeName(name);\n"
        "        if (n.Length == 0) return false;\n"
        "        return n.StartsWith(\"maxxing\", StringComparison.OrdinalIgnoreCase);\n"
        "    }",
        text,
        count=1,
        flags=re.S,
    )

    text = re.sub(
        r"foreach \(var selfKey in kv\.Value\.Apps\.Keys\.Where\(k => k\.StartsWith\(\"maxxing\", StringComparison\.OrdinalIgnoreCase\).*?\)\.ToList\(\)\)",
        "foreach (var selfKey in kv.Value.Apps.Keys.Where(k => k.StartsWith(\"maxxing\", StringComparison.OrdinalIgnoreCase)).ToList())",
        text,
    )
    text = re.sub(
        r"if \(exe\.StartsWith\(\"maxxing\", StringComparison\.Ordinal\).*?\)\n\s+return \(\"\", \"\", \"\"\);",
        "if (exe.StartsWith(\"maxxing\", StringComparison.Ordinal))\n                return (\"\", \"\", \"\");",
        text,
    )

    text = text.replace("品牌从 Maxxing 统一为 Maxxing", "品牌正式定名为 Maxxing（迈新）")
    return text if text != original else original

for path in list(root.rglob("*")):
    if not path.is_file() or ".git" in path.parts or ".github" in path.parts:
        continue
    if path.suffix.lower() not in text_exts:
        continue
    try:
        text = path.read_text(encoding="utf-8")
    except UnicodeDecodeError:
        continue
    new_text = patch_text(text)
    if new_text != text:
        path.write_text(new_text, encoding="utf-8", newline="\n")
        changed += 1

print(f"changed_files={changed}")

bad_paths = []
bad_texts = []
for path in root.rglob("*"):
    if ".git" in path.parts or ".github" in path.parts:
        continue
    rel = path.relative_to(root).as_posix()
    if old_en.lower() in rel.lower() or old_cn in rel:
        bad_paths.append(rel)
    if path.is_file() and path.suffix.lower() in text_exts:
        try:
            body = path.read_text(encoding="utf-8")
        except UnicodeDecodeError:
            continue
        if old_en.lower() in body.lower() or old_cn in body:
            bad_texts.append(rel)

print(f"legacy_paths={len(bad_paths)} legacy_texts={len(bad_texts)}")
for item in bad_paths[:20]:
    print("OLD_PATH", item)
for item in bad_texts[:20]:
    print("OLD_TEXT", item)
if bad_paths or bad_texts:
    sys.exit(1)
