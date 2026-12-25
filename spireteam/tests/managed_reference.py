"""Build private numerical test cases from observations created by the opt-in lab driver."""
from pathlib import Path
import argparse
import hashlib
import struct
import sys
import torch

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "tools" / "managed"))
from export import INPUTS, load_model, ENGINE
from infer import AdvisorEngine


def write_case(path, batch, scores, row, prev, frame):
    with path.open("wb") as f:
        f.write(struct.pack("<iii", row, prev, len(frame)))
        f.write(frame)
        for v in [batch[k] for k in INPUTS] + [scores]:
            f.write(struct.pack("<i", v.ndim))
            f.write(struct.pack("<" + "i"*v.ndim, *v.shape))
            f.write(v.detach().float().contiguous().cpu().numpy().tobytes())


def main():
    p = argparse.ArgumentParser()
    p.add_argument("captures", type=Path)
    p.add_argument("--models", type=Path, default=ENGINE/"models")
    p.add_argument("--out", type=Path, default=ROOT/".work"/"cases")
    args = p.parse_args()
    torch.set_num_threads(2)
    torch.set_num_interop_threads(1)
    made = 0
    for entry in (ENGINE/"models.sha256").read_text().splitlines():
        digest, filename = entry.split()
        role = filename.split("-")[0]
        paths = sorted(args.captures.rglob(role+"_*.frame"))
        if not paths:
            continue
        with (args.models/filename).open("rb") as inp:
            if hashlib.file_digest(inp,"sha256").hexdigest() != digest:
                raise ValueError(f"Source digest mismatch for {role}")
        m = load_model(args.models/filename,device=torch.device("cpu"),vocab_dir=ENGINE/"vocab")
        observed = []
        def hook(module, inputs, result):
            observed.append((inputs[0], result["logits"]))
        m.net.register_forward_hook(hook)
        advisor = AdvisorEngine.from_loaded_model(m,ux_guard=False)
        for f in paths:
            observed.clear()
            _,seq,prev = f.stem.split("_")
            frame = f.read_bytes()
            result = advisor.infer(req_id=int(seq),game=str(f.parent),frame_bytes=frame,prev_action=int(prev))
            assert result["ok"] and not result["character_mismatch"], result.get("error")
            answer = next(a["row"] for a in result["actions"] if not a["banned"])
            batch, scores = observed[0]
            assert scores.argmax().item() == answer
            dest = args.out / role / f.parent.relative_to(args.captures)
            dest.mkdir(exist_ok=True,parents=True)
            write_case(dest / (f.stem+".case"), batch, scores, answer, int(prev), frame)
            made += 1
        print(role, len(paths),flush=True)
    if not made:
        raise ValueError("No observations found")


if __name__ == "__main__":
    main()
