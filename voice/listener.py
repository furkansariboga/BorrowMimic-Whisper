"""Writes down what the players say, for the host's mimics. Runs on the host's own PC and uses no network.

Protocol: one JSON object per line on stdin, one JSON object per line on stdout.
With --connect the same lines travel over a connection to a port on this computer instead (CrossOver on a Mac).
Sound is base64 16-bit mono PCM at 24 kHz. Nothing is written to disk.

  in : {"op":"listen","id":7,"now":true,"pcm":"<b64>","langs":["tr","en"],"expected":"tr"}     now: somebody waits for an answer
  in : {"op":"quit"}
  out: {"event":"ready"}
       {"event":"heard","id":7,"lang":"tr","sure":0.99,"text":"...","laugh":false,"took":0.6}   text is empty when it was not clear
       {"event":"error","fatal":true,"message":"..."}
"""
import argparse
import base64
import itertools
import json
import os
import queue
import re
import socket
import sys
import threading
import time

import numpy as np

RATE = 24000
WINDOW = 1000  # 10 seconds. The model normally looks at 30, which takes almost four times as long.
LAUGH = re.compile(r"(h[aeiou])\1\1|\b[ae]?(h[aeiou])\2h?\b|\b(h[aeiou])h?\W+\3h?\b|laugh|g\u00fcl(?:\u00fc\u015f|me sesi)")
# What the recognizer writes for noise, because it learned from video subtitles.
INVENTED = ("altyaz", "abone ol", "izledi\u011finiz i\u00e7in", "subtitle", "for watching", "subscribe")
# Shown to the recognizer as if it was said just before. Without it, short orders are often misheard, above all in Turkish.
HINTS = dict(tr=" Neredesin? Buraya gel. E\u011fil, e\u011filsene! \u00c7\u00f6mel. Z\u0131pla bakay\u0131m. Feneri kapat. Ka\u00e7 ka\u00e7! Dur, beni bekle. Kap\u0131 a\u00e7\u0131k m\u0131? Nas\u0131ls\u0131n?",
             en=" Where are you? Come here. Crouch! Jump. Turn off your light. Wait for me.")


def lower(text, lang):
    if lang == "tr":  # Python lowers a dotted capital I to two characters and I to i
        text = text.replace("\u0130", "i").replace("I", "\u0131")
    return text.lower()


class Ear:
    def __init__(self, model_dir, threads):
        from faster_whisper import WhisperModel
        self.model = WhisperModel(model_dir, device="cpu", compute_type="int8", cpu_threads=threads)

    def listen(self, pcm, langs, expected=None):
        from faster_whisper.tokenizer import Tokenizer
        wav = np.frombuffer(pcm, dtype="<i2").astype(np.float32) / 32768.0
        wav = np.interp(np.arange(0, len(wav), RATE / 16000), np.arange(len(wav)), wav).astype(np.float32)
        seconds = len(wav) / 16000
        wav = np.concatenate((np.zeros(3200, np.float32), wav))[:WINDOW * 160]  # a word right at the start is easily lost
        wav = np.concatenate((wav, np.zeros(WINDOW * 160 - len(wav), np.float32)))
        sound = self.model.encode(self.model.feature_extractor(wav, padding=0)[:, :WINDOW])
        nothing = dict(lang=None, sure=0.0, text="", laugh=False)
        lang, sure = langs[0], 1.0
        if len(langs) > 1:
            found = {code.strip("<|>"): p for code, p in self.model.model.detect_language(sound)[0]}
            likely = max(found, key=found.get)
            if likely not in langs and found[likely] > 0.7 and seconds > 1.5:
                return nothing  # another language: writing it down in a wrong one only gives nonsense
            odds = {code: found.get(code, 0.0) for code in langs}
            lang = max(odds, key=odds.get)
            sure = round(odds[lang] / max(sum(odds.values()), 1e-6), 2)
            if expected in odds and lang != expected and sure < 0.95:  # a short sentence often sounds like another language
                lang, sure = expected, 0.0
        words = Tokenizer(self.model.hf_tokenizer, True, task="transcribe", language=lang)
        before = [words.sot_prev] + words.encode(HINTS[lang]) if lang in HINTS else []
        out = self.model.model.generate(sound, [before + words.sot_sequence + [words.no_timestamps]], beam_size=5, max_length=80 + len(before),
                                        return_scores=True, return_no_speech_prob=True)[0]
        text = words.decode(out.sequences_ids[0]).strip()
        low = lower(text, lang)
        if any(w in low for w in INVENTED) or out.scores[0] < -0.9 or out.no_speech_prob > 0.6 or sum(c.isalnum() for c in low) < 2:
            text = low = ""
        laugh = bool(LAUGH.search(re.sub(r"(.)\1+", r"\1", low)))  # "ahahhaa" counts as "ahaha"
        return dict(lang=lang, sure=sure, text=text, laugh=laugh)


def lower_priority():
    if os.name == "nt":
        import ctypes
        k = ctypes.windll.kernel32
        k.GetCurrentProcess.restype = ctypes.c_void_p
        k.SetPriorityClass(ctypes.c_void_p(k.GetCurrentProcess()), 0x4000)  # BELOW_NORMAL
    else:
        os.nice(10)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--model", required=True, help="folder of a faster-whisper model")
    ap.add_argument("--threads", type=int, default=4)
    ap.add_argument("--connect", type=int, metavar="PORT", help="talk to this local port instead of stdin and stdout; the first line of stdin is the password")
    args = ap.parse_args()
    sys.stdin.reconfigure(encoding="utf-8")
    # Keep the real stdout for the protocol: native libraries print to it as well.
    source = sys.stdin
    if args.connect:
        line = socket.create_connection(("127.0.0.1", args.connect), timeout=10)
        line.settimeout(None)
        line.sendall((sys.stdin.readline().strip() + "\n").encode("ascii"))
        source, out = line.makefile("r", encoding="utf-8"), line.makefile("w", encoding="utf-8", newline="\n")
    else:
        out = os.fdopen(os.dup(1), "w", encoding="utf-8", newline="\n")
    os.dup2(2, 1)
    lower_priority()

    def send(**kw):
        out.write(json.dumps(kw, ensure_ascii=True) + "\n")
        out.flush()

    try:
        ear = Ear(args.model, args.threads)
    except Exception as e:
        send(event="error", fatal=True, message=f"{type(e).__name__}: {e}")
        return 1
    send(event="ready")

    # Whatever somebody waits for goes first. The rest keeps its order.
    work, count = queue.PriorityQueue(), itertools.count()

    def read():
        try:
            for line in source:
                line = line.strip().lstrip("\ufeff")
                if not line:
                    continue
                try:
                    msg = json.loads(line)
                    work.put((-1 if msg["op"] == "quit" else 0 if msg.get("now") else 1, next(count), msg))
                except (ValueError, KeyError, TypeError) as e:
                    print(f"bad line: {e}", file=sys.stderr)
        except OSError:  # the game is gone
            pass
        work.put((-1, next(count), {"op": "quit"}))

    threading.Thread(target=read, daemon=True).start()
    while True:
        msg = work.get()[2]
        if msg["op"] == "quit":
            return 0
        start = time.time()
        try:
            heard = ear.listen(base64.b64decode(msg["pcm"]), msg["langs"], msg.get("expected"))
        except Exception as e:
            print(f"listening failed: {type(e).__name__}: {e}", file=sys.stderr)
            heard = dict(lang=None, sure=0.0, text="", laugh=False)
        send(event="heard", id=msg.get("id"), took=round(time.time() - start, 2), **heard)


if __name__ == "__main__":
    code = main()
    sys.stdout.flush()
    os._exit(code)  # the reading thread may still wait for a line
