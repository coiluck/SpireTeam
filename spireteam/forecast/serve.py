"""Private pipe between the Windows mod, a headless combat and a separate Universal policy."""
import base64
import os
import gzip
from pathlib import Path
import subprocess
import sys
from dataclasses import replace

root = Path(__file__).resolve().parents[1]
os.chdir(root / "py")
sys.path.insert(0, os.getcwd())
import numpy as np
import torch
from spire.model import packed_layout
from spire.tokenize import BatchShape
from spire.actor import TorchPolicy
from spire.evalpanel import load_policy_net
from spire.proto import parse_frame

if not torch.cuda.is_available():
    sys.exit("WSL CUDA unavailable")
vocab = root / "forecast/vocab"
net, tok, version, _ = load_policy_net("../universal115.pt", weights="ema", vocab_path=vocab/"vocab.json", catalog_path=vocab/"catalog.json")
tok.config = replace(tok.config, removal_rule=True, removal_ratings="configs/removal-ratings.json",
                     rules_mode="free", commit_select=True)
net.rules_mode = "free"
policy = TorchPolicy(net, tok, mode="greedy", version=version, use_graphs=True)
if policy.runner is None:
    sys.exit("FP32 forecast requires the CUDA graph runner")
policy.runner.dtype = torch.float32
torch.backends.cuda.matmul.allow_tf32 = False
with torch.inference_mode():
    # Pay CUDA initialization costs before accepting a live board.
    shape = policy.runner.pad_shape(BatchShape(1, tok.config.bucket(128), 16, 64, 64, 64, 256))
    _, size = packed_layout(shape, tok.width, policy.draw_k, random_ban_input=policy.random_ban_input)
    policy.runner.run_packed(torch.zeros(size, dtype=torch.uint8, pin_memory=True), shape, 1)
    torch.cuda.synchronize()
os.environ["SPIREHOST_GAME_DIR"] = str(root / "host/game")
host = subprocess.Popen([root / "forecast/dotnet", root / "forecast/SpireHost.dll", "--replay-mcr", "--forecast"],
                        stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                        text=True, errors="replace")
try:
    for line in host.stdout:
        if line.startswith("OBS "):
            _, choices, data = line.split()
            frame = parse_frame(base64.b64decode(data))
            rows = np.fromstring(choices, sep=",", dtype=int)
            samples = tok.encode_batch([frame], sort=False).samples()
            logits = policy.finish(policy.launch(samples, np.array([frame.n_actions]))).logits[0]
            print(int(rows[logits[rows].argmax()]), file=host.stdin, flush=True)
        elif line.startswith(("READY", "RESULT ", "FAIL ")):
            if line.startswith("READY"):
                print("READY 115-fp32", flush=True)
            else:
                print(line, end="", flush=True)
            request = sys.stdin.readline()
            if not request:
                break
            host.stdin.write(gzip.decompress(base64.b64decode(request)).decode() + "\n")
            host.stdin.flush()
        else:
            print(line, end="", file=sys.stderr)
finally:
    host.kill()
    host.wait()
    policy.close()
