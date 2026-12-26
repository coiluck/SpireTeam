"""Export the Universal actor with PyTorch 2.8 and ONNX opset 18 in WSL."""

from pathlib import Path
import sys, torch, onnx
import onnxruntime as ort

root = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(root / "tools/managed"))
work = root / ".work/forecast"
work.mkdir(parents=True, exist_ok=True)
import export as X

torch.set_num_threads(8)
import torch.nn.functional as F


def bag(ids, table, mode, padding_idx):
    assert mode == "sum" and padding_idx == 0 and ids.dim() == 2
    return (F.embedding(ids, table) * (ids != 0).to(table.dtype).unsqueeze(-1)).sum(1)


F.embedding_bag = bag
from torch.onnx import symbolic_helper as H


def nd(reduction):
    def f(g, x, dim, index, src, alpha=None):
        d = H._maybe_get_const(dim, "i")
        if d == 1:
            assert H._get_tensor_rank(x) == 2
            T = lambda v: g.op("Transpose", v, perm_i=[1, 0])
            return T(
                g.op(
                    "ScatterND",
                    T(x),
                    H._unsqueeze_helper(g, g.op("Cast", index, to_i=7), [-1]),
                    T(src),
                )
            )
        assert d == 0, d
        kw = dict(reduction_s=reduction) if reduction != "none" else {}
        return g.op(
            "ScatterND",
            x,
            H._unsqueeze_helper(g, g.op("Cast", index, to_i=7), [-1]),
            src,
            **kw,
        )

    return f


torch.onnx.register_custom_op_symbolic("aten::index_add", nd("add"), 18)
torch.onnx.register_custom_op_symbolic("aten::index_copy", nd("none"), 18)
with torch.inference_mode():
    checkpoint = work / "universal115.pt"
    X.migrate_checkpoint(X.ENGINE / "models/UNIVERSAL-distill-u3734-291M-ema.pt", checkpoint)
    m = X.load_checkpoint(
        checkpoint,
        device=torch.device("cpu"),
        vocab_dir=X.ENGINE / "vocab",
    )
    jit = X.Actor(m).eval()
    args = X.dummy(m, 21, 13, 6, 4, 7)
    for k, a in zip(X.INPUTS, args):
        print(k, a.dtype, tuple(a.shape))
ax = {
    "types": {0: "n"},
    "raw": {0: "n"},
    "rel": {0: "n"},
    "dest": {0: "n"},
    "edges": {0: "e"},
    "tok_mask": {1: "tok"},
    "act_mask": {1: "act"},
    "kid_mask": {0: "kid"},
    "var_mask": {0: "var"},
    "logits": {1: "act"},
}
O = {
    k: getattr(torch.Tensor, k)
    for k in ("scatter_", "__and__", "__or__", "__rand__", "__ror__")
}


def sc(self, dim, index, source, *a, **k):
    return O["scatter_"](
        self, dim, index, int(source) if type(source) is bool else source, *a, **k
    )


for k, fn in O.items():
    setattr(
        torch.Tensor,
        k,
        sc
        if k == "scatter_"
        else (
            lambda fn: (
                lambda o, x: fn(
                    o, torch.tensor(x, dtype=torch.bool) if type(x) is bool else x
                )
            )
        )(fn),
    )
torch.onnx.export(
    jit,
    args,
    work / "raw.onnx",
    input_names=list(X.INPUTS),
    output_names=["logits"],
    dynamic_axes=ax,
    opset_version=18,
    dynamo=False,
)
# The exporter generates scalar fallback branches for scatter_reduce.
# All inputs here have positive rank. Verify the selected branch is identity.

from onnx import helper as h, TensorProto as P

m = onnx.load(work / "raw.onnx")
g = m.graph
ren = {}
nodes = []
for n in g.node:
    if n.op_type == "If":
        e = next(a.g for a in n.attribute if a.name == "else_branch")
        assert all(x.op_type == "Identity" for x in e.node)
        src = {x.output[0]: x.input[0] for x in e.node}
        for o, b in zip(n.output, e.output):
            ren[o] = src[b.name]
    else:
        nodes.append(n)


def res(x):
    while x in ren:
        x = ren[x]
    return x


for n in nodes:
    for i, x in enumerate(n.input):
        n.input[i] = res(x)
del g.node[:]
g.node.extend(nodes)
del g.value_info[:]
m = onnx.shape_inference.infer_shapes(m)
g = m.graph
ty = {
    v.name: v.type.tensor_type.elem_type
    for v in list(g.value_info) + list(g.input) + list(g.output)
}
out = []
c = 0
small = {P.BOOL, P.INT8, P.INT16}
for n in g.node:
    t = ty.get(n.output[0]) if n.output else None
    if n.op_type == "Where" and t is None:
        print("untyped", n.name)
    if n.op_type == "Where" and t in small:
        c += 1
        k = f"_w{c}"
        out += [
            h.make_node("Cast", [n.input[1]], [k + "a"], to=P.INT32),
            h.make_node("Cast", [n.input[2]], [k + "b"], to=P.INT32),
            h.make_node("Where", [n.input[0], k + "a", k + "b"], [k + "o"]),
            h.make_node("Cast", [k + "o"], [n.output[0]], to=t),
        ]
    else:
        out.append(n)
del g.node[:]
g.node.extend(out)
del g.value_info[:]
onnx.checker.check_model(m)
onnx.save(m, work / "fixed.onnx")
print("ifs removed", len(set(ren)), "where rewritten", c)

options = ort.SessionOptions()
options.graph_optimization_level = ort.GraphOptimizationLevel.ORT_ENABLE_EXTENDED
options.optimized_model_filepath = str(work / "actor.onnx")
ort.InferenceSession(
    str(work / "fixed.onnx"), options, providers=["CPUExecutionProvider"]
)
