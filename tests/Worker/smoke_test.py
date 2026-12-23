"""Exercise the actual local pipe server without modifying input cards."""
import argparse
import base64
import os
from pathlib import Path
import subprocess
import time
import uuid

HERE = Path(__file__).resolve().parent


def encoded(text):
    return base64.b64encode(str(text).encode("utf-8")).decode("ascii")


def request(name, mode, source, destination):
    path = "\\\\.\\pipe\\" + name
    for _ in range(300):
        try:
            pipe = open(path, "r+b", buffering=0)
            break
        except OSError:
            time.sleep(.1)
    else:
        raise RuntimeError("Worker pipe did not become available")
    with pipe:
        pipe.write((f"C1\t{mode}\t{encoded(source)}\t{encoded(destination)}\n").encode("utf-8"))
        for raw in pipe:
            fields = raw.decode("utf-8").rstrip("\r\n").split("\t")
            if fields[0] in ("OK", "ERR"):
                return fields[0], base64.b64decode(fields[1]).decode("utf-8")
    raise RuntimeError("Worker closed pipe before a result")


def main():
    p = argparse.ArgumentParser()
    p.add_argument("--worker", type=Path, required=True)
    p.add_argument("inputs", nargs="+", type=Path)
    p.add_argument("--out", type=Path, required=True)
    p.add_argument("--cache", type=Path, help="isolated fingerprint cache directory")
    p.add_argument("--modes", nargs="+", default=["compact", "balanced", "quality"])
    args = p.parse_args()
    args.out.mkdir(parents=True, exist_ok=True)
    name = "kkcard-qa-" + uuid.uuid4().hex
    env = os.environ.copy()
    env["KKCARD_WORKER_CACHE"] = str((args.cache or args.out / ".worker-cache").resolve())
    worker = subprocess.Popen([str(args.worker.resolve()), "--pipe", name],
                              creationflags=subprocess.CREATE_NO_WINDOW, env=env)
    successes = 0
    try:
        for src in args.inputs:
            for mode in args.modes:
                dest = (args.out / f"{src.stem}-{mode}-{uuid.uuid4().hex}.png").resolve()
                started = time.monotonic()
                status, message = request(name, mode, src.resolve(), dest)
                print(f"{src.name} {mode}: {status} {message} ({time.monotonic()-started:.1f}s)", flush=True)
                if status == "OK":
                    successes += 1
                    assert dest.is_file() and dest.read_bytes()[:8] == b"\x89PNG\r\n\x1a\n"
                else:
                    assert not dest.exists(), "Failed job left an output"
        assert successes > 0, "No card was compressed; supply an original card with compressible ME textures"
        status, message = request(name, "invalid", args.inputs[0].resolve(), (args.out / "unused.png").resolve())
        assert status == "ERR", (status, message)
        print("Invalid mode rejected:", message)
    finally:
        worker.terminate()
        worker.wait(timeout=10)


if __name__ == "__main__":
    main()
