"""Gera docs/Manual.html a partir de docs/MANUAL.md (requer: pip install markdown)."""
import pathlib
import markdown

root = pathlib.Path(__file__).resolve().parent.parent
md = (root / "docs" / "MANUAL.md").read_text(encoding="utf-8")
body = markdown.markdown(md, extensions=["tables", "fenced_code", "toc", "sane_lists"])
html = f"""<!DOCTYPE html>
<html lang="pt-BR"><head><meta charset="utf-8"><title>Manual do Backup Escola</title>
<style>
body{{font-family:'Segoe UI',Arial,sans-serif;max-width:960px;margin:24px auto;padding:0 20px;color:#1f2937;line-height:1.55}}
h1{{color:#0f3d6e;border-bottom:3px solid #2563eb;padding-bottom:6px}} h2{{color:#0f3d6e;margin-top:34px;border-bottom:1px solid #dde3ea;padding-bottom:4px}} h3{{color:#185a9d}}
table{{border-collapse:collapse;width:100%;margin:10px 0}} th,td{{border:1px solid #dde3ea;padding:6px 9px;text-align:left;vertical-align:top}} th{{background:#f3f6fa}}
code{{background:#f3f6fa;padding:1px 4px;border-radius:4px}} pre{{background:#f3f6fa;padding:12px;border-radius:6px;overflow:auto}} pre code{{background:none;padding:0}}
blockquote{{border-left:4px solid #2563eb;margin:12px 0;padding:6px 14px;background:#eff6ff}}
</style></head><body>
{body}
</body></html>
"""
(root / "docs" / "Manual.html").write_text(html, encoding="utf-8")
print("docs/Manual.html gerado")
