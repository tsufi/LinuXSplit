#!/usr/bin/env python3
"""Minimal LiveSplit Server client for LinuXSplit (or LiveSplit). Standard library only.

Usage: livesplit_server_client.py [host] [port] [token]
Prints the timer phase, split and time once a second. With a token it authenticates first (needed for control
from another computer; LinuXSplit extension, LiveSplit itself does not know `auth`).
"""
import socket
import sys
import time

host = sys.argv[1] if len(sys.argv) > 1 else "127.0.0.1"
port = int(sys.argv[2]) if len(sys.argv) > 2 else 16834
token = sys.argv[3] if len(sys.argv) > 3 else None

with socket.create_connection((host, port), timeout=5) as sock:
    reader = sock.makefile("r", encoding="utf-8", newline="\r\n")

    def ask(command: str) -> str:
        sock.sendall((command + "\r\n").encode("utf-8"))
        return reader.readline().rstrip("\r\n")

    if token:
        print("auth:", ask("auth " + token))
    while True:
        phase = ask("getcurrenttimerphase")
        index = ask("getsplitindex")
        name = ask("getcurrentsplitname")
        current = ask("getcurrenttime")
        delta = ask("getdelta")
        print(f"{phase:10} split {index:>3} {name:30} {current:>12} {delta:>8}")
        time.sleep(1)
