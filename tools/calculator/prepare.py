"""Generate the current game's detached finisher calculation before compiler discovery."""
from pathlib import Path
import fcntl
import hashlib
import json
import subprocess
import sys

HERE = Path(__file__).resolve().parent



def digest(path):
    return hashlib.sha256(Path(path).read_bytes()).hexdigest()


def prepare(hot, managed, workspace, output):
    workspace, output = Path(workspace).resolve(), Path(output).resolve()
    # Every caller writes the same generated tree. Keep its receipt check and
    # replacement together so a second build cannot delete source under the
    # first, and a waiting build can reuse the completed matching output.
    output.mkdir(parents=True, exist_ok=True)
    with (output / '.prepare.lock').open('a') as lock:
        fcntl.flock(lock, fcntl.LOCK_EX)
        return _prepare(hot, managed, workspace, output)


def _prepare(hot, managed, workspace, output):
    oracle = workspace.parent / "yisim/tools/game_oracle_builder"
    descriptions = workspace / "reports/yxp/retail-language-gamewide-20261031/refresh-review/card-descriptions/OwnedAccumulatedText.cs"
    hot, managed = Path(hot), Path(managed)
    sources = [Path(__file__), HERE / 'Builder.cs', HERE / 'Builder.csproj', HERE / 'OracleBuilder.cs', descriptions,
               *[oracle / name for name in ('SeededChoicesRewriter.cs',
                   'strip_policy.json', 'seeded_rng_sites.json', 'OracleChoices.cs.txt')]]
    inputs = {str(path): digest(path) for path in [hot, *sources, *sorted(managed.glob('*.dll'))]}
    receipt = output / 'embedded-completion.json'
    try:
        prior = json.loads(receipt.read_text())
        runtime_files = {str(path.relative_to(output)) for path in (output / 'runtime').glob('*.cs')}
        if prior['inputs'] == inputs and prior['outputs'] and set(prior['outputs']) == runtime_files and all(
                (output / path).is_file() and digest(output / path) == sha
                for path, sha in prior['outputs'].items()):
            return sources
    except (OSError, ValueError, KeyError):
        pass
    output.mkdir(exist_ok=True)
    with (output / 'builder.log').open('w') as log:
        subprocess.run(['dotnet', 'build', str(HERE / 'Builder.csproj'), '-v:q', '--nologo',
                        '-p:NuGetAudit=false', '-p:OracleBuilderRoot=' + str(oracle)], check=True, stdout=log, stderr=subprocess.STDOUT,
                       cwd=workspace)
        subprocess.run(['dotnet', str(HERE / 'bin/Debug/net9.0/Builder.dll'), str(hot),
                        str(managed), str(output), str(descriptions)], check=True, stdout=log, stderr=subprocess.STDOUT,
                       cwd=workspace)
    executor = (output / 'runtime/BattleExecuter.cs').read_text()
    character = (output / 'runtime/BattleCharacter.cs').read_text()
    action = (output / 'runtime/CardActionBase.cs').read_text()
    for text, marker, expected in (
        (executor, 'selection.TurnStarted(', 1),
        (executor, 'selection.CardResolved(DeathCheck())', 1),
        (character, 'selection.Hit(', 1),
        (character, 'selection.GuardConsumed(', 1),
        (character, 'selection.GuardChanged(', 0),
        (action, 'selection.CardStarted(', 1),
        (action, 'selection.CardEnded(', 1),
    ):
        if text.count(marker) != expected:
            raise ValueError('Current combat selection point changed: ' + marker)
    for card, expected in (('1000045', 1), ('10000047', 0)):
        text = (output / ('runtime/Card_' + card + '.cs')).read_text()
        if text.count('selection.DirectAttackStarted(') != expected or text.count('selection.DirectAttackEnded(') != expected:
            raise ValueError('Current finishing card attack changed: ' + card)
    outputs = {str(p.relative_to(output)): digest(p) for p in sorted((output / 'runtime').glob('*.cs'))}
    receipt.write_text(json.dumps(dict(version=1, inputs=inputs, outputs=outputs), indent=2) + '\n')
    return sources


if __name__ == '__main__':
    prepare(*sys.argv[1:])
