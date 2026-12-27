"""Stands in for Claude Code in tests: signed in, and calls every odd ten seconds good. Writes what it was sent to STAND_IN_LOG."""
import json, os, re, sys

if sys.argv[1:2] == ["auth"]:
    print(json.dumps({"loggedIn": True}))
    sys.exit()
content = json.loads(sys.stdin.buffer.readline())["message"]["content"]
text = content[-1]["text"]
rules = open(sys.argv[sys.argv.index("--system-prompt-file") + 1], encoding="utf-8").read()
with open(os.environ["STAND_IN_LOG"], "w", encoding="utf-8") as log:
    json.dump({"pictures": sum(c["type"] == "image" for c in content), "text": text, "rules": rules}, log)
h, m, s = map(int, re.search(r"recording is (\d+):(\d+):(\d+)", text).groups())
clock = lambda t: f"{t // 3600}:{t // 60 % 60:02}:{t % 60:02}"
names = {1: ("Police chase through the alley, crashes into a taco truck", 9), 2: ("Walks to the shop, nothing happens", 5), 4: ("Shootout at the warehouse gate", 7)}
moments = []
for i, t in enumerate(range(0, h * 3600 + m * 60 + s, 10)):
    what, score = names.get(i, ("Standing in the menu", 2))
    moments.append({"from": clock(t), "to": clock(t + 10), "what": what, "score": score})
print(json.dumps({"type": "system", "subtype": "init"}))
print(json.dumps({"type": "result", "is_error": False, "result": json.dumps({"moments": moments})}))
