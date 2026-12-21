"""Check the actual conditioner input and zero-init equivalence on live observations."""
import torch
from dataclasses import replace
from spire.actor import seed_to_wire
from spire.evalpanel import load_policy_net
from spire.host import HostConfig, HostProcess, real_host_spec
from spire.schema import G
from spire.tokenize import batch_to

spec = real_host_spec("configs/hosts/linux_lowmem.toml")
def load(name):
    return load_policy_net("../" + name, device="cpu", vocab_path=spec.vocab, catalog_path=spec.catalog)[:2]

base, _ = load("universal115.pt")
net, tok = load("phase4/custom.pt")
tok.config = replace(tok.config, removal_ratings="configs/removal-ratings.json", rules_mode="free", commit_select=True)
masks = [0] + [1 << i for i in range(21)] + [2097133]
frames = []
for args, count in [((), 1), (("--blitz",), 1), (("--custom", ",".join(map(str, masks))), len(masks))]:
    with HostProcess(HostConfig(command=(*spec.command, *args), env=spec.process_env(),
                                log_path="../phase4/flags.log")) as host:
        for _ in range(count):
            f = host.reset(seed_to_wire("VM7VTTASL3D8"), [5, 10], 5, flags=15131)
            assert not f.is_terminal
            frames.append(f)
expected = [0, 0] + [(1 << 21) | m for m in masks]
assert [int(f.gvals[G.CUSTOM_RULES]) for f in frames] == expected
seen = []
net.custom_proj.register_forward_pre_hook(lambda layer, args: seen.append(args[0].cpu()))
with torch.inference_mode():
    batch = batch_to(tok.collate([tok.encode(f) for f in frames]), "cpu")
    old, new = base(batch), net(batch)
    assert torch.equal(seen[0], (torch.tensor(expected)[:, None] >> torch.arange(22)) & 1)
    for key in old:
        if torch.is_tensor(old[key]):
            torch.testing.assert_close(old[key], new[key], atol=0, rtol=0)
    print(len(frames), "flags and outputs match", list(old))
