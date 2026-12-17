#!/usr/bin/env python3
"""LinuXSplit integration API client (version 1). Standard library only (polling, no WebSocket library needed).

Usage: integration_api_client.py [base-url] [token]
  base-url defaults to http://127.0.0.1:27458/api/v1; a token is needed from another computer.
Shows the run and today's statistics, then prints new events (Start, Split, Reset, Finish, Gold, PersonalBest)
exactly once, resuming by event id after reconnects or LinuXSplit restarts.
"""
import json
import sys
import time
import urllib.error
import urllib.request

base = sys.argv[1] if len(sys.argv) > 1 else "http://127.0.0.1:27458/api/v1"
token = sys.argv[2] if len(sys.argv) > 2 else None


def get(path: str):
    request = urllib.request.Request(base + path)
    if token:
        request.add_header("Authorization", "Bearer " + token)
    with urllib.request.urlopen(request, timeout=5) as response:
        return json.load(response)


def fmt(ms):
    if ms is None:
        return "-"
    s = abs(ms) / 1000
    text = f"{int(s // 3600)}:{int(s % 3600 // 60):02}:{s % 60:05.2f}" if s >= 3600 else f"{int(s // 60)}:{s % 60:05.2f}"
    return ("-" if ms < 0 else "") + text


state = get("/state")
stats = state.get("stats") or {}
run = stats.get("run", {})
print(f"{state['game']} - {state['category']}: {state['phase']}, split {state['splitIndex'] + 1}/{state['splitCount']}, "
      f"attempts {state['attemptCount']}")
print(f"Today ({stats.get('day')}): {run.get('attempts', 0)} attempts, {run.get('resets', 0)} resets, "
      f"{run.get('completed', 0)} completed, last reset: {run.get('lastResetSplitName') or '-'}")

last_id = None
seen = set()
while True:
    try:
        reply = get("/events" + (f"?since={last_id}" if last_id else ""))
        for event in reply["events"]:
            if event["id"] in seen:  # ids are stable: never handle an event twice
                continue
            seen.add(event["id"])
            last_id = event["id"]
            print(f"{event['at']} {event['kind']:12} {event.get('splitName') or '':30} {fmt(event.get('realMs'))}")
    except (urllib.error.URLError, ConnectionError, TimeoutError) as error:
        print("waiting for LinuXSplit:", error)
    time.sleep(1)
