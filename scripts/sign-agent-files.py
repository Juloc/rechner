#!/usr/bin/env python3
"""Signs every file of the agent folder (FILE.sig beside FILE) with an OpenSSH private key, and checks each signature with the agent's own code and built-in public keys,
so a release with a key the agents do not know fails here and not on the machines. Run by the release workflow:
    python3 -I scripts/sign-agent-files.py --key <private key file> [--folder <agent folder>]
The key is read by ssh-keygen only; nothing of it is printed. Exit 1 when anything fails, with no signature left behind."""
import argparse
import importlib.util
import os
import subprocess
import sys

FOLDER = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "agent")
AGENT = "rechner-agent.py"


def load_agent(folder):
    sys.dont_write_bytecode = True          # no __pycache__ in the folder that goes into the image
    spec = importlib.util.spec_from_file_location("agent_being_signed", os.path.join(folder, AGENT))
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def sign(folder, key):
    agent = load_agent(folder)
    names = sorted(n for n in os.listdir(folder) if n.endswith((".py", ".sh")))
    done = []
    try:
        for name in names:
            path = os.path.join(folder, name)
            signature = path + agent.SIGNATURE_SUFFIX
            if os.path.exists(signature):
                os.remove(signature)          # ssh-keygen would ask before it overwrites
            done.append(signature)
            subprocess.run(["ssh-keygen", "-q", "-Y", "sign", "-f", key, "-n", agent.UPDATE_NAMESPACE + ":" + name, path], stdin=subprocess.DEVNULL, check=True, timeout=60)
            with open(path, "rb") as f, open(signature, "rb") as s:
                agent.verify_signature(f.read(), s.read(), name)
            os.chmod(signature, 0o644)          # public, and the server's user must read it
    except BaseException:
        for signature in done:
            if os.path.exists(signature):
                os.remove(signature)
        raise
    return names


def main(argv=None):
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("--key", required=True, help="the private key file (mode 0600)")
    p.add_argument("--folder", default=FOLDER)
    args = p.parse_args(argv)
    try:
        names = sign(args.folder, args.key)
    except Exception as e:  # noqa: BLE001
        print("signing failed: %s" % e, file=sys.stderr)
        return 1
    print("signed: " + ", ".join(names))
    return 0


if __name__ == "__main__":
    sys.exit(main())
