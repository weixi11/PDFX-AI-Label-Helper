"""Check the saved fixture independently of PDF-XChange."""
from pathlib import Path
from pypdf import PdfReader

folder = Path("obj/testdata")
saved = max(folder.glob("saved-*.pdf"), key=lambda f: f.stat().st_mtime)
source, result = [PdfReader(file).pages[0]["/Annots"] for file in ("obj/fixture.pdf", saved)]
assert len(source) == len(result) == 3
for index, (original, written) in enumerate(zip(source,result)):
    before, after = original.get_object(), written.get_object()
    for name in ("/F", "/C", "/BS", "/L", "/Vertices", "/IT", "/Cap", "/NM"):
        assert before.get(name) == after.get(name), name
    for key in ("/R", "/A", "/X", "/D", "/Subtype"):
        assert before["/Measure"][key] == after["/Measure"][key], key
    label = f"VP/UPVC/100/3.000/{index}"
    assert after["/Contents"].splitlines() == [label, before["/Contents"].splitlines()[1]]
    if "/RC" in before:
        assert before["/RC"].replace("OLD",label) == after["/RC"]
print("PASS saved geometry, flags, style, scale, units, value, label, rich text")
