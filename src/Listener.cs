using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace BorrowMimic
{
    /// <summary>
    /// Host only. Runs the speech recognizer as a separate low-priority process on this PC. It writes down what a player says to a mimic,
    /// so the mimic can answer that, and every phrase that is kept, so the right one can be found later. Without it everything works
    /// as well, only that the mimic does not understand words.
    /// </summary>
    internal class Listener : MonoBehaviour
    {
        internal static Listener Instance;

        private class Job { internal string Player; internal int Start; internal float Asked; internal Clip Clip; internal byte[] Sound; internal short[] Pcm; internal bool Now, LanguageKnown; internal float Seconds; }

        // What was said lately and when, so that an answer finds its question.
        private class Heard { internal string Player; internal int Start, End; internal Meaning Meaning; }

        private const float TooLate = 6f;        // seconds; an answer after that sounds strange
        private const int Gap = 4500;            // milliseconds between a question and its answer at most
        private const int MostWaiting = 60;

        private readonly ConcurrentQueue<JObject> _replies = new ConcurrentQueue<JObject>();
        private readonly Dictionary<int, Job> _jobs = new Dictionary<int, Job>();
        private readonly List<Heard> _heard = new List<Heard>();
        private readonly Dictionary<string, string> _language = new Dictionary<string, string>();
        private readonly List<(Job Job, Task<short[]> Work)> _unpacking = new List<(Job, Task<short[]>)>();
        private readonly object _starting = new object();
        private volatile VoiceLink _link;
        private bool _ready, _broken;
        private int _number, _crashes;

        private void Awake() => Instance = this;
        private void OnApplicationQuit() => Stop();

        /// <summary>The recognizer runs, so the answer can depend on what was said.</summary>
        internal bool Listens => _ready;

        /// <summary>A mimic is near: this may be meant for it. start: in milliseconds of the room's clock.</summary>
        internal void Ask(string player, int start, short[] pcm) => Take(new Job { Player = player, Start = start, Pcm = pcm, Now = true });
        internal void Ask(string player, int start, byte[] sound) => Take(new Job { Player = player, Start = start, Sound = sound, Now = true });

        /// <summary>A phrase that a mimic may repeat later.</summary>
        internal void Learn(Clip clip)
        {
            // It was said to a mimic a moment ago and is known already.
            var known = _heard.FirstOrDefault(h => h.Player == clip.Owner && h.Start == clip.Start);
            if (known != null) { clip.Meaning = known.Meaning; Link(); return; }
            Take(new Job { Player = clip.Owner, Start = clip.Start, Clip = clip, Sound = clip.Sound });
        }

        private void Take(Job job)
        {
            if (!Plugin.UnderstandWords.Value || _broken) return;
            if (_link == null) Begin();
            if (_link == null || (!job.Now && _jobs.Count + _unpacking.Count >= MostWaiting)) return;
            job.Asked = Time.time;
            if (job.Pcm != null) Send(job);
            else _unpacking.Add((job, Task.Run(() => Audio.Unpack(job.Sound))));
        }

        private void Send(Job job)
        {
            // Too short to tell the language: trust what is known about this player.
            _language.TryGetValue(job.Player, out var known);
            job.LanguageKnown = known != null && job.Pcm.Length < 2 * Audio.Rate;
            var bytes = new byte[job.Pcm.Length * 2];
            Buffer.BlockCopy(job.Pcm, 0, bytes, 0, bytes.Length);
            job.Seconds = (float)job.Pcm.Length / Audio.Rate;
            int id = _number++;
            _jobs[id] = job;
            _link.Send(JsonConvert.SerializeObject(new { op = "listen", id, now = job.Now, pcm = Convert.ToBase64String(bytes), langs = job.LanguageKnown ? new[] { known } : Words.Languages, expected = known }));
            job.Pcm = null;
            job.Sound = null;
        }

        private void Update()
        {
            while (_replies.TryDequeue(out var reply)) Handle(reply);
            for (int i = 0; i < _unpacking.Count; i++)
            {
                var (job, work) = _unpacking[i];
                if (!work.IsCompleted) continue;
                _unpacking.RemoveAt(i--);
                if (work.IsFaulted || _link == null) continue;
                job.Pcm = work.Result;
                Send(job);
            }
        }

        private void Handle(JObject reply)
        {
            switch ((string)reply["event"])
            {
                case "ready":
                    _ready = true;
                    Plugin.Log.LogInfo("The speech recognizer is ready.");
                    break;
                case "heard":
                    if (!_jobs.TryGetValue((int)reply["id"], out var job)) break; // the player has left
                    _jobs.Remove((int)reply["id"]);
                    Understood(job, (string)reply["text"], (string)reply["lang"], (float)reply["sure"], (bool)reply["laugh"]);
                    break;
                case "error":
                    Plugin.Log.LogWarning("Speech recognizer: " + reply["message"]);
                    if ((bool?)reply["fatal"] == true) _broken = true;
                    break;
                case "exit":
                    bool again = !_broken && _crashes++ < 2;
                    _link = null;
                    _ready = false;
                    _jobs.Clear();
                    _broken = !again;
                    Plugin.Log.LogWarning("The speech recognizer stopped." + (again ? " It starts again with the next phrase." : " Mimics go by the situation only."));
                    break;
            }
        }

        private void Understood(Job job, string text, string language, float sure, bool laugh)
        {
            // Never the words themselves: a log file is easily passed on.
            var meaning = Words.Understand(text, language, laugh);
            Plugin.Log.LogDebug($"Heard after {Time.time - job.Asked:0.0} s: language {language ?? "?"}, asks {meaning.Asks ?? "nothing"}, says {string.Join(", ", meaning.Says)}");
            if (language != null && !job.LanguageKnown && sure >= 0.6f && meaning.Clear) _language[job.Player] = language;
            if (!_heard.Any(h => h.Player == job.Player && h.Start == job.Start))
                _heard.Add(new Heard { Player = job.Player, Start = job.Start, End = unchecked(job.Start + (int)(1000f * job.Seconds)), Meaning = meaning });
            if (_heard.Count > 60) _heard.RemoveAt(0);
            if (job.Clip != null) job.Clip.Meaning = meaning;
            Link();
            if (job.Now && Time.time - job.Asked < TooLate) Mimic.Understood(job.Player, meaning);
        }

        // Question and answer do not always arrive in this order, so the latest phrases are looked at again.
        private void Link()
        {
            var memory = VoiceNet.Instance.Memory;
            foreach (var player in memory.Players)
                foreach (var clip in memory.Of(player).Reverse().Take(6))
                {
                    if (clip.AskedThen != null || !clip.Scene.IsReply) continue;
                    clip.AskedThen = _heard.Where(h => h.Player != player && h.Meaning.Clear && unchecked(clip.Start - h.End) is int pause && pause > -700 && pause < Gap)
                        .OrderBy(h => unchecked(clip.Start - h.End)).FirstOrDefault()?.Meaning;
                }
        }

        // ---- the program

        internal static readonly bool OnMac = Mac.Host() == "Darwin";
        internal static string Shared => Path.GetDirectoryName(ModelDownload.Folder);
        internal static string Archive => VoiceProgram.Archive(Plugin.Folder, OnMac);
        internal static string Python => Archive is string packed ? Path.Combine(VoiceProgram.Folder(packed, Shared), OnMac ? Path.Combine("bin", "python3.12") : "python.exe") : null;
        private static string Model => Path.Combine(ModelDownload.Folder, "whisper-small");

        /// <summary>The listening program has to be unpacked.</summary>
        internal static bool NeedsProgram => Archive != null && !File.Exists(Python);
        internal static bool NeedsModel => Archive != null && !ModelDownload.Complete;

        /// <summary>The program and the model have arrived.</summary>
        internal void Retry()
        {
            _broken = false;
            _crashes = 0;
            if (_link == null) Begin();
        }

        private void Begin()
        {
            if (!Plugin.UnderstandWords.Value) return;
            if (Archive == null || NeedsProgram || NeedsModel)
            {
                _broken = true; // until the download calls Retry
                Plugin.Log.LogInfo(Archive == null ? "The listening program is missing in the mod's folder. Mimics go by the situation only." : "The speech model is not here yet. Until then mimics go by the situation only.");
                return;
            }
            try
            {
                lock (_starting)
                    _link = OnMac
                        ? Mac.Start(Plugin.Folder, Python, Model, Plugin.CpuThreads.Value, Received, Ended)
                        : VoiceLink.Windows(Python, $"-I \"{Path.Combine(Plugin.Folder, "voice", "listener.py")}\" --model \"{Model}\" --threads {Plugin.CpuThreads.Value}", Plugin.Folder, Received, Ended);
            }
            catch (Exception e)
            {
                _broken = true;
                Plugin.Log.LogError("The speech recognizer did not start: " + e.Message);
            }
        }

        // Other threads. The lock waits until _link is set, so a program that ends at once is noticed.
        private void Received(VoiceLink link, string text)
        {
            var reply = JObject.Parse(text);
            lock (_starting) if (link == _link) _replies.Enqueue(reply);
        }

        private void Ended(VoiceLink link, string problem)
        {
            if (problem != null) Plugin.Log.LogWarning("Speech recognizer: " + problem);
            lock (_starting) if (link == _link) _replies.Enqueue(new JObject { ["event"] = "exit" });
        }

        /// <summary>The player has left or does not want to be imitated any more.</summary>
        internal void Forget(string player)
        {
            _language.Remove(player);
            _heard.RemoveAll(h => h.Player == player);
            _unpacking.RemoveAll(u => u.Job.Player == player);
            foreach (int id in _jobs.Where(j => j.Value.Player == player).Select(j => j.Key).ToList()) _jobs.Remove(id);
        }

        /// <summary>The match is over. The program ends, too, and frees its memory.</summary>
        internal void Stop()
        {
            _link?.Close();
            _link = null;
            _ready = _broken = false;
            _crashes = 0;
            _jobs.Clear();
            _heard.Clear();
            _language.Clear();
            _unpacking.Clear();
            while (_replies.TryDequeue(out _)) { }
        }
    }
}
