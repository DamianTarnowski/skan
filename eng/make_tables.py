"""Makes the tables of src/Skan/Pdf/Data from the files Adobe publishes under the BSD licence (see NOTICE).

    python eng/make_tables.py <folder>

The folder needs glyphlist.txt and zapfdingbats.txt from github.com/adobe-type-tools/agl-aglfn, and UniJIS-UTF16-H, UniJIS2004-UTF16-H, UniGB-UTF16-H, UniCNS-UTF16-H,
UniKS-UTF16-H and UniAKR-UTF16-H from github.com/adobe-type-tools/cmap-resources.
"""
import re
import struct
import sys
import zlib
from pathlib import Path

SOURCE, TARGET = Path(sys.argv[1]), Path(__file__).resolve().parent.parent / "src/Skan/Pdf/Data"


def pack(data):
    deflate = zlib.compressobj(9, zlib.DEFLATED, -15)
    return deflate.compress(data) + deflate.flush()


def names():
    lines = []
    for file in ("glyphlist.txt", "zapfdingbats.txt"):
        for line in (SOURCE / file).read_text("ascii").splitlines():
            if line and line[0] != "#":
                name, codes = line.split(";")
                lines.append(name + " " + "".join(chr(int(code, 16)) for code in codes.split()))
    return pack("\n".join(lines).encode("utf-8"))


def rank(code):
    """Of several characters drawn alike the ordinary one wins over those kept only for old character sets."""
    return code in range(0x2E80, 0x2FE0) or code in range(0xF900, 0xFB00) or code in range(0x2F800, 0x2FA20) or code in range(0xE000, 0xF900) or code == 0xA0 or code == 0xAD


def cids(*files):
    found = {}
    for file in files:
        text = (SOURCE / file).read_text("latin-1")
        def add(code, cid):
            raw = bytes.fromhex(code)
            char = raw.decode("utf-16-be")
            if len(char) == 1 and (cid not in found or rank(ord(char)) < rank(found[cid])):
                found[cid] = ord(char)
        for body in re.findall(r"begincidchar(.*?)endcidchar", text, re.S):
            for code, cid in re.findall(r"<([0-9a-fA-F]+)>\s+(\d+)", body):
                add(code, int(cid))
        for body in re.findall(r"begincidrange(.*?)endcidrange", text, re.S):
            for low, high, cid in re.findall(r"<([0-9a-fA-F]+)>\s*<([0-9a-fA-F]+)>\s+(\d+)", body):
                for i in range(int(high, 16) - int(low, 16) + 1):
                    add(f"{int(low, 16) + i:0{len(low)}x}", int(cid) + i)
    count = max(found) + 1
    low = [found.get(cid, 0) if found.get(cid, 0) < 0x10000 else 0 for cid in range(count)]
    steps = [(value - before) & 0xFFFF for value, before in zip(low, [0] + low)]
    high = [(cid, code) for cid, code in sorted(found.items()) if code > 0xFFFF]
    # Differences between neighbours, first all the low bytes and then all the high ones, pack to a third of the size.
    return pack(struct.pack("<HH", count, len(high)) + bytes(s & 255 for s in steps) + bytes(s >> 8 for s in steps) + b"".join(struct.pack("<HI", *one) for one in high)), len(found)


TARGET.mkdir(exist_ok=True)
(TARGET / "glyphs.bin").write_bytes(names())
for name, files in {"japan1": ["UniJIS-UTF16-H", "UniJIS2004-UTF16-H"], "gb1": ["UniGB-UTF16-H"], "cns1": ["UniCNS-UTF16-H"], "korea1": ["UniKS-UTF16-H"], "kr": ["UniAKR-UTF16-H"]}.items():
    data, count = cids(*files)
    (TARGET / f"{name}.bin").write_bytes(data)
    print(name, count, "characters,", len(data), "bytes")
print("glyphs", (TARGET / "glyphs.bin").stat().st_size, "bytes")
