"""Run with WSL Ubuntu-22.04 from the workspace. Use the pinned evaluation game and SDK."""
from pathlib import Path
import shutil
import subprocess
import tempfile

here = Path(__file__).resolve().parent
root = here.parents[1]
evaluation = Path.home() / 'spireteam'
with tempfile.TemporaryDirectory() as tmp:
    host = Path(tmp) / 'host'
    shutil.copytree(evaluation/'host', host, ignore=shutil.ignore_patterns('out','game','publicized','obj','bin'))
    for name in ('game','publicized'):
        (host/name).symlink_to(evaluation/'host'/name)
    subprocess.run(['patch','-p1'], input=(here/'host.patch').read_text(), text=True, cwd=host, check=True)
    for src in here.glob('*.cs'):
        shutil.copyfile(src, host/'SpireHost.Replay'/src.name)
    # The live mod's own legal actions and win history, so that both sides give the model the same input.
    for name in ('CombatDecision.cs','WinHistory.cs'):
        shutil.copyfile(root/'spireteam/vendor/Encoder'/name, host/'SpireHost.Replay'/name)
    subprocess.run([root/'sdk/dotnet','build','SpireHost','-c','Release','-p:NuGetAudit=false'], cwd=host, check=True)
    dest = evaluation/'forecast'
    shutil.copytree(host/'out/bin/SpireHost/release', dest, dirs_exist_ok=True)
    shutil.copyfile(here/'serve.py', dest/'serve.py')
    (dest/'dotnet').unlink(missing_ok=True)
    (dest/'dotnet').symlink_to(root/'sdk/dotnet')
