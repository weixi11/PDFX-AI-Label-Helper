"""Synthetic measurement annotations and page rotations, no source drawings."""
from pathlib import Path
from pypdf import PdfWriter
from pypdf.generic import TextStringObject
from pypdf.generic import DictionaryObject, NameObject, ArrayObject, DecodedStreamObject, read_object
from io import BytesIO

def obj(s):
    return read_object(BytesIO(s.encode('ascii')),None)

def create(path):
    pdf=PdfWriter()
    for rot in [0,90,180,270]:
        page=pdf.add_blank_page(600,700)
        page.rotate(rot)
        page[NameObject('/Resources')]=obj('<< /Font << /F1 << /Type /Font /Subtype /Type1 /BaseFont /Helvetica >> >> >>')
        stream=DecodedStreamObject()
        stream.set_data(b'BT /F1 20 Tf 75 605 Td (100 VP F/B TO L/L) Tj 0 -32 Td (80 RWP AT L/L T/B) Tj ET')
        page[NameObject('/Contents')]=pdf._add_object(stream)
        marks=ArrayObject()
        for i,(kind,geo,units) in enumerate([
            ('Line','/L [80 490 300 490] /Cap true','m'),
            ('PolyLine','/Vertices [80 310 80 370 300 370]','m'),
            ('Polygon','/Vertices [80 150 80 230 300 230 300 150]','m2')]):
            y=[490,370,230][i]
            value=["2.20","2.80","1.76"][i]
            a=obj(f"""<< /Type /Annot /Subtype /{kind} /IT /{kind}Dimension /F 516
                /NM (fixture-{i}) /Contents (OLD\\n{value} {units} ) /C [0.8 0.1 0.1] /BS << /W 2 >>
                /Rect [60 {y-95} 330 {y+30}] {geo} /Measure << /Type /Measure /Subtype /RL /R (1 pt = 0.01 m)
                /X [<< /U (m) /C 0.01 >>] /D [<< /U (m) /C 1 >>] /A [<< /U (m2) /C 1 >>] >> >>""")
            if i>0:
                a[NameObject('/RC')]=TextStringObject(f'<body xmlns="http://www.w3.org/1999/xhtml" style="font-family:Arial;font-size:10pt;color:#112233;text-align:center;"><p><span>OLD</span></p><p><span>{value} {units} </span></p></body>')
            marks.append(pdf._add_object(a))
        page[NameObject('/Annots')]=marks
    pdf.write(path)

if __name__=='__main__':
    create(Path('obj/fixture.pdf'))
