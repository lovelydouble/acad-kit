# -*- coding: utf-8 -*-
"""Batch rename namespaces across .cs files, preserving BOM."""
import os, sys

ROOT = r"E:\Code\CADPlugs.Infrastructure"
TARGETS = [os.path.join(ROOT, "src"), os.path.join(ROOT, "samples")]

REPLACEMENTS = [
    ("TSY.XX.CADPlugs.Infrastructure.CAD", "AcadKit.CadTools"),  # longest first
    ("TSY.XX.CADPlugs.Infrastructure", "AcadKit"),
    ("TSY_XX_CADPlugs", "ACADKIT"),
]

total_files = 0
for base in TARGETS:
    for dirpath, _, files in os.walk(base):
        for fn in files:
            if not fn.endswith(".cs"):
                continue
            path = os.path.join(dirpath, fn)
            with open(path, "rb") as f:
                raw = f.read()
            has_bom = raw.startswith(b"\xef\xbb\xbf")
            text = raw.decode("utf-8-sig")
            new = text
            counts = []
            for old, repl in REPLACEMENTS:
                n = new.count(old)
                if n:
                    new = new.replace(old, repl)
                counts.append(n)
            if new != text:
                data = new.encode("utf-8")
                if has_bom:
                    data = b"\xef\xbb\xbf" + data
                with open(path, "wb") as f:
                    f.write(data)
                total_files += 1
                rel = os.path.relpath(path, ROOT)
                print(f"{rel}: CAD-ns={counts[0]} infra={counts[1]} prefix={counts[2]}")

print(f"\nModified {total_files} files")

# leftover check
leftover = 0
for base in TARGETS:
    for dirpath, _, files in os.walk(base):
        for fn in files:
            if not fn.endswith(".cs"):
                continue
            path = os.path.join(dirpath, fn)
            with open(path, "rb") as f:
                t = f.read().decode("utf-8-sig", errors="replace")
            for pat in ("TSY.XX.CADPlugs.Infrastructure", "TSY_XX_CADPlugs"):
                if pat in t:
                    print(f"LEFTOVER {pat} in {os.path.relpath(path, ROOT)}")
                    leftover += 1
print("Leftover:", leftover)
