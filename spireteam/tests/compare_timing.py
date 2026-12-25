"""Compare two isolated plain runs at the input to Policy.Predict."""
from pathlib import Path
import argparse
import struct


def frames(folder):
    result = {}
    for path in sorted(folder.glob("*.frame")):
        data = path.read_bytes()
        header = struct.unpack_from("<16i", data)
        if header[0] != 1112494163 or header[7] != len(data) or header[9] != 64:
            raise ValueError(f"Unexpected SpireHost frame in {path}")
        # Hd.HostUs, header word 14, is elapsed encoding time. Keep every
        # other byte, plus the role, sequence and previous row in the name.
        result[path.name] = data[:56] + data[60:]
    if not result:
        raise ValueError(f"No model inputs found in {folder}")
    return result


def compare(now, smart):
    if now.resolve() == smart.resolve():
        raise ValueError("Provide two separate runs")
    original, candidate = frames(now), frames(smart)
    if original.keys() != candidate.keys():
        raise ValueError(f"Different sequences or choices: {original.keys() ^ candidate.keys()}")
    for name, frame in original.items():
        if frame != candidate[name]:
            raise ValueError(f"Different model input for {name}")
    print(f"Matched {len(original)} predictions, excluding only the encoding timer")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("now", type=Path)
    parser.add_argument("smart", type=Path)
    args = parser.parse_args()
    compare(args.now, args.smart)
