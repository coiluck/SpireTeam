"""Run with WSL Ubuntu-22.04 from the workspace. Use the pinned evaluation game and SDK."""
from pathlib import Path
import shutil
import subprocess
import tempfile
import sys

here = Path(__file__).resolve().parent
root = here.parents[1]
evaluation = Path.home() / 'spireteam'
target = sys.argv[1] if len(sys.argv) > 1 else 'local'
assert target in ('win','linux','local')
work = here.parent/'.work/forecast'
with tempfile.TemporaryDirectory() as tmp:
    host = Path(tmp) / 'host'
    shutil.copytree(evaluation/'host', host, ignore=shutil.ignore_patterns('out','game','publicized','obj','bin'))
    for name in ('game','publicized'):
        (host/name).symlink_to(evaluation/'host'/name)
    subprocess.run(['patch','-p1'], input=(here/'host.patch').read_text(), text=True, cwd=host, check=True)
    for src in here.glob('*.cs'):
        shutil.copyfile(src, host/'SpireHost.Replay'/src.name)
    # The live mod's own legal actions and win history, so that both sides give the model the same input.
    key = Path('SpireHost.Obs/Encoding/PublicCardKey.cs')
    shutil.copyfile(here.parent/'vendor/Encoder'/key, host/key)
    for name in ('CombatDecision.cs','WinHistory.cs','SelectionOptions.cs'):
        shutil.copyfile(root/'spireteam/vendor/Encoder'/name, host/'SpireHost.Replay'/name)
    if target == 'win':
        replay = host/'SpireHost.Replay'
        for src in [*(here.parent/'src/Neural').glob('*.cs'), *(here.parent/'.work/neural').glob('*.g.cs')]:
            shutil.copyfile(src, replay/src.name)
        project = replay/'SpireHost.Replay.csproj'
        refs = ''.join(f'<Reference Include="{name}" HintPath="{work}/{name}.dll" Private="true"/>'
                       for name in ('Microsoft.ML.OnnxRuntime', 'System.Numerics.Tensors'))
        project.write_text(project.read_text().replace('</Project>', f"""
  <PropertyGroup><DefineConstants>$(DefineConstants);WINDOWS_FORECAST</DefineConstants></PropertyGroup>
  <ItemGroup>{refs}</ItemGroup>
</Project>"""))
    subprocess.run([root/'sdk/dotnet','build','SpireHost','-c','Release','-p:NuGetAudit=false'], cwd=host, check=True)
    dest = evaluation/'forecast' if target == 'local' else work/target
    shutil.copytree(host/'out/bin/SpireHost/release', dest, dirs_exist_ok=True)
    if target != 'local':
        sys.exit(0)
    shutil.copyfile(here/'serve.py', dest/'serve.py')
    (dest/'dotnet').unlink(missing_ok=True)
    (dest/'dotnet').symlink_to(root/'sdk/dotnet')
