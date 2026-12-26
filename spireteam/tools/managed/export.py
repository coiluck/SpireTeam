"""Ahead-of-time SpireNet policy export. This is a developer tool, never included in the mod.

The graph is lowered to direct, statically compiled C# method calls. The resulting
safetensors files only contain numeric data. No model-supplied code or interpreter
is used by the game. Unsupported graph operators fail the build.
"""
from __future__ import annotations

import argparse
import collections
import hashlib
import json
import math
from pathlib import Path
import re
import struct
import sys
import warnings
from tempfile import TemporaryDirectory

import numpy as np
import torch

ROOT = Path(__file__).resolve().parents[2]
ENGINE = ROOT / "engine"
sys.path.insert(0, str(ENGINE))
from infer import load_model as load_checkpoint
from spire.tokenize import Sample, history_width, Ent

# v0.115 appends three vocabulary entries without moving existing IDs or
# changing tensor shapes. Keep the original checkpoint and its digest intact.
def migrate_checkpoint(source, destination):
    expected, name = (ENGINE / "models.sha256").read_text().split()
    if source.name != name or hashlib.sha256(source.read_bytes()).hexdigest() != expected:
        raise ValueError("Unexpected Universal weights")
    ck = torch.load(source, map_location="cpu", weights_only=True)
    extra = ck["extra"]
    if (extra["vocab_hash"], extra["catalog_hash"]) != (-2099757099, -1799481386):
        raise ValueError("Expected the v0.114 Universal checkpoint")
    extra.update(vocab_hash=-730061003, catalog_hash=435026937,
                 vocab_version=5, game_version="v0.115.0")
    torch.save(ck, destination)


def load_model(path, **kwargs):
    with TemporaryDirectory() as tmp:
        migrated = Path(tmp) / path.name
        migrate_checkpoint(path, migrated)
        return load_checkpoint(migrated, **kwargs)


INPUTS = ("types", "raw", "rel", "dest", "edges", "tok_mask", "act_mask",
          "kid_mask", "var_mask", "cond", "history")


class Actor(torch.nn.Module):
    def __init__(self, model):
        super().__init__()
        self.net = model.net
        self.net.act_score._forward_hooks.clear()

    def forward(self, *values):
        return self.net(dict(zip(INPUTS, values)))["logits"]


def dummy(model, tok, kid, var, act, edge):
    tags = [int(Ent.GLOBAL), int(Ent.DECISION)] + [3] * (tok-2) + [4]*kid + [5]*var + [int(Ent.ACTION)]*act
    n = len(tags)
    sample = Sample(np.array(tags, np.int8), np.zeros((n, model.tok.width), np.int16),
                    np.full((n, 3), -1, np.int16), np.zeros((edge, 3), np.int16),
                    np.array([0, 2, 2, 3, 0, 0], np.int16), (tok, kid, var, act),
                    np.zeros(history_width(model.tok.width), np.int16))
    batch = model.tok.collate([sample])
    return tuple(batch[k] for k in INPUTS)


def trace(model):
    # PyTorch's tracer cannot represent a Python bool in these Scalar overloads.
    # Change the literal spelling during capture only and verify against eager mode.
    def scatter(self, dim, index, source, *args, **kwargs):
        return original["scatter_"](self, dim, index, int(source) if type(source) is bool else source,
                                    *args, **kwargs)

    def wrap(fn):
        return lambda obj, x: fn(obj, torch.tensor(x, dtype=torch.bool) if type(x) is bool else x)

    actor = Actor(model).eval()
    original = {k: getattr(torch.Tensor, k) for k in ("scatter_", "__and__", "__or__", "__rand__", "__ror__")}
    try:
        for k, fn in original.items():
            setattr(torch.Tensor, k, scatter if k == "scatter_" else wrap(fn))
        with warnings.catch_warnings():
            warnings.simplefilter("ignore", torch.jit.TracerWarning)
            jit = torch.jit.trace(actor, dummy(model, 21, 13, 6, 4, 7), strict=False, check_trace=False)
            jit = torch.jit.freeze(jit.eval(), optimize_numerics=False)
    finally:
        for k, fn in original.items():
            setattr(torch.Tensor, k, fn)
    for dimensions in [(51, 120, 78, 9, 2), (9, 0, 0, 7, 0), (31, 2, 5, 4, 0)]:
        b = dummy(model, *dimensions)
        torch.testing.assert_close(actor(*b), jit(*b))
    return jit


def literal(num):
    if num is None:
        return "null"
    if isinstance(num, bool):
        return "1" if num else "0"
    if isinstance(num, int):
        if num == 2**63 - 1:
            return "int.MaxValue"
        if not -2**31 <= num <= 2**31-1:
            raise ValueError(num)
        return str(num)
    if isinstance(num, float):
        if math.isinf(num):
            return "float.NegativeInfinity" if num < 0 else "float.PositiveInfinity"
        if not math.isfinite(num):
            raise ValueError(num)
        return repr(num) + "f"
    if isinstance(num, str):
        return json.dumps(num)
    if isinstance(num, list):
        return "new int[] { " + ", ".join(map(literal, num)) + " }"
    if isinstance(num, torch.device):
        return "null"
    raise TypeError(type(num))


def lower(op, args):
    """Return one strongly typed C# expression. Drop only known inference defaults."""
    def call(name, *xs):
        return name + "(" + ", ".join(xs) + ")"

    def number(a):
        return a if re.fullmatch(r"-?\d+|int.MaxValue", a) else f"Dim({a})"

    def i(pos):
        return number(args[pos])

    a = args[0]
    b = args[1] if len(args) >= 2 else None
    if op in ("Int", "NumToTensor", "ScalarImplicit", "contiguous"):
        return a
    if op == "to":
        assert args[2:] == ["0", "0", "null"]
        return call("ConvertTo", a, i(1)) if b in ("0", "1", "2", "3", "4", "11") else a
    if op == "size":
        return call("Size", a, i(1))
    if op == "numel":
        return f"{a}.Count"
    if op == "slice":
        assert args[4] == "1"
        return call("Slice", a, i(1), i(2), i(3))
    if op in ("select", "transpose"):
        return call(op.title(), a, i(1), i(2))
    if op in ("reshape", "view", "expand", "permute"):
        return call("Reshape" if op == "view" else op.title(), a, b)
    if op in ("unsqueeze", "squeeze", "unbind", "cat", "stack"):
        return call(op.title(), a, i(1))
    if op == "chunk":
        return call("Chunk", a, i(1), i(2))
    if op == "split_with_sizes":
        return call("Split", a, b, i(2))
    if op == "index":
        return call("Index", a, b)
    if op == "embedding":
        assert args[-2:] == ["0", "0"]
        return call("Rows", a, b)
    if op == "embedding_bag":
        assert args[3:] == ["0", "0", "0", "null", "0", "0"]
        return call("Bag", *args[:3])
    if op == "repeat_interleave":
        assert args[2] in ("0", "null") and args[3] == "null"
        return call("RepeatRows", a, i(1), "true" if args[2] == "null" else "false")
    if op in ("index_select", "gather", "index_copy", "index_add"):
        if op == "index_add":
            assert args[4] == "1"
        return call({"index_select": "IndexSelect", "gather": "Gather", "index_copy": "IndexCopy",
                     "index_add": "IndexAdd"}[op], a, i(1), *args[2:(4 if op in ("index_copy", "index_add") else 3)])
    if op in ("scatter_reduce", "scatter_reduce_", "scatter_"):
        if op != "scatter_":
            assert args[5] == "1" and args[4] in ('"amin"', '"amax"')
        mode = {"\"amin\"": "-1", "\"amax\"": "1"}[args[4]] if op != "scatter_" else "0"
        return call("Scatter", a, i(1), args[2], args[3], mode, "true" if op.endswith("_") else "false")
    if op == "arange":
        params = args[:-4]
        return call("Range", *[number(s) for s in params])
    if op in ("zeros", "empty", "ones", "full", "new_zeros"):
        return call("Full", b if op == "new_zeros" else a,
                    b if op == "full" else "1" if op == "ones" else "0")
    if op in ("zeros_like", "ones_like"):
        return call("Full", f"{a}.Shape", "1" if op == "ones_like" else "0")
    if op in ("fill_", "zero_"):
        return call("Fill", a, b if op == "fill_" else "0")
    if op == "copy_":
        return call("CopyInto", a, b)
    if op == "clone":
        return call("Clone", a)
    if op in ("clamp", "clamp_", "clamp_min", "clamp_max"):
        return call("Clamp", a, "null" if op == "clamp_max" else b,
                    b if op == "clamp_max" else "null" if op == "clamp_min" else args[2],
                    "true" if op.endswith("_") else "false")
    if op == "masked_fill":
        return call("Where", b, args[2], a)
    if op == "where":
        return call("Where", *args)
    if op == "addcmul":
        assert args[3] == "1" and len(args) == 5
        return call("AddMul", *args[:3], args[4])
    if op in ("sign", "abs", "log1p", "round", "neg", "bitwise_not", "gelu"):
        if op == "gelu":
            assert b == '"tanh"'
        return call("Unary", a, "U." + op.replace("bitwise_not", "not").title())
    if op in ("add", "sub", "mul", "mul_", "div", "rsub", "eq", "ne", "ge", "gt", "le", "lt", "maximum",
              "minimum", "__rshift__", "__and__", "__or__", "remainder", "floor_divide"):
        assert args[2:] in ([], ["1"])
        func = op.strip("_").replace("floor_divide", "floor").title()
        return call("Binary", a, b, "B." + func, *(["true"] if op == "mul_" else []))
    if op == "sum":
        assert args[2:] == ["0", "null"]
        return call("Sum", a, b)
    if op == "any":
        assert args[2] == "0"
        return call("Any", a, i(1))
    if op == "cumsum":
        assert args[1:] == ["0", "null"]
        return call("CumSum", a)
    if op == "sort":
        assert args[1:] == ["-1", "0"]
        return call("Sort", a)
    if op == "linear":
        return call("Linear", *args)
    if op == "layer_norm":
        return call("LayerNorm", *args[:5])
    if op == "scaled_dot_product_attention":
        assert args[4:] == ["0.0f", "0", "null", "0"]
        return call("Attention", *args[:4])
    raise ValueError(f"Unsupported operator {op} {args}")


def generate(jit, role):
    graph = jit.graph
    refs, attrs, weights, code = {}, {}, [], []
    inputs = list(graph.inputs())
    attrs[inputs[0]] = jit
    assert len(inputs) == len(INPUTS) + 1
    for idx, v in enumerate(inputs[1:]):
        refs[v] = f"v[{idx}]"
    slot = len(INPUTS)
    lists = 0
    previous = ""

    def bind(value, obj):
        if isinstance(obj, torch.Tensor):
            name = re.sub(r"[^a-zA-Z0-9_.]", "_", value.debugName())
            refs[value] = f"w[{len(weights)}]"
            weights.append((name, obj.detach().to(torch.float32).contiguous().cpu().numpy()))
        elif isinstance(obj, (torch.ScriptModule, torch.jit.ScriptModule)) or hasattr(obj, "_c"):
            attrs[value] = obj
        else:
            refs[value] = literal(obj)

    for n in graph.nodes():
        op = n.kind().split("::")[1]
        outputs = list(n.outputs())
        first = outputs[0]
        if op == "Constant":
            bind(first, first.toIValue())
            continue
        if op == "GetAttr":
            bind(first, getattr(attrs[list(n.inputs())[0]], n.s("name")))
            continue
        args = [refs[x] for x in n.inputs()]
        if op == "ListConstruct":
            kind = str(first.type())
            if kind == "List[int]":
                args = [s if re.fullmatch("-?[0-9]+", s) else f"Dim({s})" for s in args]
                arr = "int"
            else:
                arr = "T?" if "null" in args else "T"
            refs[first] = f"new {arr}[] {{ " + ", ".join(args) + " }"
            continue
        location = n.sourceRange().splitlines()[0] if n.sourceRange() else ""
        line = re.search(r"([a-z_0-9]+\.py)\((\d+)\)", location)
        module = n.scopeName().split("/")[-1].replace("__module.", "")
        label = (line[1] + ":" + line[2] if line and line[1] != "module.py" else module)
        if label != previous and label and re.fullmatch(r"[a-zA-Z0-9._:]+", label):
            code.append("// " + label)
            previous = label
        if op == "ListUnpack":
            for j, v in enumerate(outputs):
                refs[v] = f"{args[0]}[{j}]"
            continue
        expr = lower(op, args)
        if op == "embedding_bag":
            assert not any(v.uses() for v in outputs[1:])
        if op == "sort" or str(first.type()) == "List[Tensor]":
            target = f"parts[{lists}]"
            lists += 1
            if op == "sort":
                for j, v in enumerate(outputs):
                    refs[v] = f"{target}[{j}]"
            else:
                refs[first] = target
        elif expr == args[0] and op in ("Int", "ScalarImplicit", "NumToTensor", "to", "contiguous"):
            refs[first] = expr
            continue
        else:
            target = f"v[{slot}]"
            refs[first] = target
            slot += 1
        code.append(f"{target} = {expr};")
    lines = ["// Generated by tools/managed/export.py from SpireNet (MIT, YuuLuo).",
             "// Each stage is ordinary compiled C#. v = activations, w = constant tensors.",
             "#nullable enable", "using static SpireTeam.Neural.T;", "namespace SpireTeam.Neural;",
             f"internal static class Net_{role}", "{",
             "    internal static T Run(T[] inputs, T[] w)", "    {", f"        var v = new T[{slot}];",
             "        inputs.CopyTo(v, 0);", f"        var parts = new T[{lists}][];"]
    chunks = [code[i:i+112] for i in range(0, len(code), 112)]
    lines.extend(f"        Stage{i}(v, w, parts);" for i in range(len(chunks)))
    lines.extend(["        return " + refs[next(graph.outputs())] + ";", "    }"])
    for i, chunk in enumerate(chunks):
        lines.extend(["", f"    private static void Stage{i}(T[] v, T[] w, T[][] parts)", "    {"])
        lines.extend("        " + s for s in chunk)
        lines.append("    }")
    lines.append("}")
    return "\n".join(lines) + "\n", weights


def write_data(path, meta, weights):
    header = {"__metadata__": {k: str(v) for k,v in meta.items()}}
    offset = 0
    for i,(name, arr) in enumerate(weights):
        header[f"{i:04d}.{name}"] = dict(dtype="F32", shape=list(arr.shape),
                                        data_offsets=[offset, offset + arr.nbytes])
        offset += arr.nbytes
    buf = json.dumps(header, separators=(",", ":")).encode()
    buf += b" " * (-len(buf) % 8)
    with path.open("wb") as out:
        out.write(struct.pack("<Q", len(buf)))
        out.write(buf)
        for _, arr in weights:
            out.write(arr.tobytes(order="C"))


def main():
    p = argparse.ArgumentParser()
    p.add_argument("--models", type=Path, default=ENGINE/"models")
    p.add_argument("--out", type=Path, default=ROOT/".work"/"neural")
    args = p.parse_args()
    args.out.mkdir(parents=True, exist_ok=True)
    torch.set_num_threads(2)
    torch.set_num_interop_threads(1)
    with torch.inference_mode():
        for entry in (ENGINE/"models.sha256").read_text().splitlines():
            digest, name = entry.split()
            role = name.split("-")[0]
            path = args.models/name
            model = load_model(path, device=torch.device("cpu"), vocab_dir=ENGINE/"vocab")
            from layout import emit
            emit(model, args.out, role)
            jit = trace(model)
            cs, weights = generate(jit, role)
            target = args.out/(role + ".safetensors")
            # Use Universal's original training flags, without the additional
            # calculator flags enabled by the solo advisor.
            flags = model.ckpt_reset_flags
            if flags != 15131:
                raise ValueError("Unexpected Universal observation flags")
            meta = dict(format="SpireMate.1", role=role, source_sha256=digest, flags=flags,
                        vocab=model.vocab.hash, catalog=model.catalog.hash)
            write_data(target, meta, weights)
            checksum = hashlib.sha256(target.read_bytes()).hexdigest()
            cs = cs.replace("    internal static T Run(", f'    internal const string Sha256 = "{checksum}";\n    internal static T Run(')
            (args.out/f"Net_{role}.g.cs").write_text(cs, encoding="utf-8", newline="\n")
            print(f"{role}: {len(weights)} tensors, {target.stat().st_size:,} bytes",flush=True)


if __name__ == "__main__":
    main()
