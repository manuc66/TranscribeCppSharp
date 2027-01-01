#!/usr/bin/env python3
"""Generate src/CodeVad/Model.cs from upstream/src/l0/model.c.

The C tables are the learned parameters of code-vad.  They are copied value
by value so the C# port reads the same bytes as the C library; the script fails
on any declaration shape it does not understand instead of skipping it.
"""
from __future__ import annotations

import re
import struct
import sys
from decimal import Decimal
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
MODEL_C = ROOT / "upstream/src/l0/model.c"
MODEL_H = ROOT / "upstream/src/l0/model.h"
OUT = ROOT / "src/CodeVad/Model.cs"


def as_float32(value: Decimal) -> float:
    """Round a decimal to the nearest IEEE-754 binary32 value."""
    f = float(value)
    bits = struct.unpack("<I", struct.pack("<f", f))[0]
    best = None
    for b in range(max(0, bits - 2), min(2**32, bits + 3)):
        cand = struct.unpack("<f", struct.pack("<I", b))[0]
        err = abs(Decimal.from_float(cand) - value)
        if best is None or err < best[0]:
            best = (err, cand)
    assert best is not None
    return best[1]


def parse_float(token: str) -> float:
    token = token.strip()
    assert token.endswith("f") or token.endswith("F"), token
    token = token[:-1]
    if token.lower().startswith(("0x", "+0x", "-0x")) or "p" in token.lower():
        return as_float32(Decimal.from_float(float.fromhex(token)))
    return as_float32(Decimal(token))


def format_float(value: float) -> str:
    text = repr(value)
    if "e" not in text and "E" not in text and "." not in text:
        text += ".0"
    return text + "f"


def split_top(text: str) -> list[str]:
    parts = []
    depth = 0
    current = []
    for ch in text:
        if ch == "{":
            depth += 1
        elif ch == "}":
            depth -= 1
        if ch == "," and depth == 0:
            parts.append("".join(current).strip())
            current = []
        else:
            current.append(ch)
    tail = "".join(current).strip()
    if tail:
        parts.append(tail)
    return parts


def parse_values(text: str, ctype: str):
    def atom(token: str):
        token = token.strip()
        if ctype == "float":
            return format_float(parse_float(token))
        return token

    def expr(fragment: str):
        fragment = fragment.strip()
        if fragment.startswith("{"):
            return [expr(part) for part in split_top(fragment[1:-1].strip())]
        return atom(fragment)

    return expr(text)


def value_depth(values) -> int:
    if isinstance(values, str):
        return 0
    if not values:
        return 1
    return 1 + max(value_depth(v) for v in values)


def base_type(ctype: str) -> str:
    return {
        "float": "float",
        "uint16_t": "ushort",
        "uint8_t": "byte",
        "signed char": "sbyte",
        "cv_idx": "byte",
    }[ctype]


def csharp_type(ctype: str, dims: int) -> str:
    return base_type(ctype) + "[]" * dims


def render_array(values, dims: int, base_type: str, indent: str) -> str:
    if dims == 1:
        assert all(isinstance(v, str) for v in values)
        return "new " + base_type + "[]\n" + indent + "{\n" + ",\n".join(
            indent + "    " + v for v in values
        ) + ",\n" + indent + "}"
    inner = ",\n".join(
        indent + "    " + render_array(v, dims - 1, base_type, indent + "    ") for v in values
    )
    return "new[]\n" + indent + "{\n" + inner + ",\n" + indent + "}"


def main() -> int:
    source = MODEL_C.read_text()
    header = MODEL_H.read_text()

    # Constants from model.h that the C# port needs.
    constants = {}
    for name in [
        "CV_HD_CUES",
        "CV_HD_FEATS",
        "CV_K0",
        "CV_PRIOR",
        "CV_NU",
        "CV_FEAT_DELTA",
        "CV_M2_K",
        "CV_M2_KS",
        "CV_M2_N",
        "CV_M5_N",
        "CV_M5_B",
        "CV_M5_S",
        "CV_V_N",
        "CV_V_ROWS",
        "CV_U3_BIAS",
        "CV_RAMP_T0",
        "CV_RAMP_LEN",
    ]:
        m = re.search(rf"^#define\s+{name}\s+(.+?)\s*(?:/\*.*)?$", header, re.M)
        if not m:
            raise SystemExit(f"missing #define {name}")
        constants[name] = m.group(1).strip()

    decls = re.finditer(
        r"^const\s+((?:signed char)|(?:float)|(?:uint16_t)|(?:uint8_t)|(?:cv_idx))\s+"
        r"(\w+)((?:\[[^\]]+\])+)\s*=\s*(\{.*?\});",
        source,
        re.M | re.S,
    )

    fields = []
    seen = set()
    for m in decls:
        ctype, name, dims_text, body = m.groups()
        values = parse_values(body, ctype)
        dims = value_depth(values)
        seen.add(name)
        cs_name = "".join(part.capitalize() for part in name.split("_"))
        cs_name = "Cv" + cs_name[2:]
        cs_type = csharp_type(ctype, dims)
        literal = render_array(values, dims, base_type(ctype), "        ")
        fields.append((name, cs_name, cs_type, literal))

    expected = {
        "cv_norm_mu",
        "cv_norm_isd",
        "cv_feat",
        "cv_prior_raw",
        "cv_prior_jit",
        "cv_m2_w",
        "cv_m2_b",
        "cv_m2_s",
        "cv_m5_w",
        "cv_m5_mu",
        "cv_m5_isd",
        "cv_v_w",
        "cv_v_idx",
        "cv_v_b",
        "cv_v_s",
        "cv_u3_th",
    }
    missing = expected - seen
    if missing:
        raise SystemExit(f"declarations not parsed: {sorted(missing)}")

    lines = [
        "// <auto-generated>",
        "// Generated by tools/gen_model_csharp.py from upstream/src/l0/model.c.",
        "// Upstream: code-vad bd26517bc9e1784fc9323435d1a725a2b4272672 (MIT).",
        "// Do not edit by hand; rerun the generator.",
        "// </auto-generated>",
        "namespace CodeVad;",
        "",
        "/// <summary>Learned parameter tables of code-vad, copied from model.c.</summary>",
        "internal static class Model",
        "{",
    ]
    for name, value in constants.items():
        cs_name = "Cv" + "".join(part.capitalize() for part in name.split("_")[1:])
        if name in ("CV_PRIOR", "CV_M5_B", "CV_M5_S", "CV_U3_BIAS"):
            lines.append(f"    internal const float {cs_name} = {format_float(parse_float(value))};")
        else:
            lines.append(f"    internal const int {cs_name} = {value};")
    lines.append("")
    for _, cs_name, cs_type, literal in fields:
        lines.append(f"    internal static readonly {cs_type} {cs_name} = {literal};")
        lines.append("")
    lines.append("}")
    lines.append("")
    OUT.write_text("\n".join(lines))
    print(f"wrote {OUT} ({len(fields)} tables)")
    return 0


if __name__ == "__main__":
    sys.exit(main())
