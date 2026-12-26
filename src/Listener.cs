using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace BorrowMimic
{
    /// <summary>
    /// Host only. Runs the speech recognizer on a thread of its own, inside the game. It writes down what a player says to a mimic,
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

        private class Reply { internal int Id = -1; internal Whisper.Result Heard; internal string Problem; }

        /// <summary>One run of the recognizer, from the first phrase of a match to its end. Everything in here happens on its thread.</summary>
        private class Worker
        {
            private readonly object _lock = new object();
            private readonly Queue<(int Id, short[] Pcm, string[] Languages, string Expected)> _now = new Queue<(int, short[], string[], string)>(), _later = new Queue<(int, short[], string[], string)>();
            private bool _stop;
            internal readonly ConcurrentQueue<Reply> Replies = new ConcurrentQueue<Reply>();
            internal volatile bool Ready;

            internal Worker(string folder, string model, int threads) =>
                new Thread(() => Work(folder, model, threads)) { IsBackground = true, Name = "BorrowMimicWhisper listening", Priority = System.Threading.ThreadPriority.BelowNormal }.Start();

            internal void Add(int id, bool now, short[] pcm, string[] languages, string expected)
            {
                lock (_lock) { (now ? _now : _later).Enqueue((id, pcm, languages, expected)); Monitor.Pulse(_lock); }
            }

            /// <summary>It ends after the phrase it is reading and gives its memory back.</summary>
            internal void Stop() { lock (_lock) { _stop = true; Monitor.Pulse(_lock); } }

            private void Work(string folder, string model, int threads)
            {
                Whisper ear = null;
                try
                {
                    ear = new Whisper(folder, model, threads);
                    Ready = true;
                    while (true)
                    {
                        (int Id, short[] Pcm, string[] Languages, string Expected) next;
                        lock (_lock)
                        {
                            while (!_stop && _now.Count + _later.Count == 0) Monitor.Wait(_lock);
                            if (_stop) return;
                            next = (_now.Count > 0 ? _now : _later).Dequeue(); // whatever somebody waits for goes first
                        }
                        Replies.Enqueue(new Reply { Id = next.Id, Heard = ear.Listen(next.Pcm, Audio.Rate, next.Languages, next.Expected) });
                    }
                }
                catch (Exception e) { Replies.Enqueue(new Reply { Problem = e.Message }); }
                finally { ear?.Dispose(); }
            }
        }

        private readonly Dictionary<int, Job> _jobs = new Dictionary<int, Job>();
        private readonly List<Heard> _heard = new List<Heard>();
        private readonly Dictionary<string, string> _language = new Dictionary<string, string>();
        private readonly List<(Job Job, Task<short[]> Work)> _unpacking = new List<(Job, Task<short[]>)>();
        private Worker _worker;
        private bool _told, _broken;
        private int _number, _crashes;

        private void Awake() => Instance = this;
        private void OnApplicationQuit() => Stop();

        /// <summary>The recognizer runs, so the answer can depend on what was said.</summary>
        internal bool Listens => _worker != null && _worker.Ready;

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
            if (_worker == null) Begin();
            if (_worker == null || (!job.Now && _jobs.Count + _unpacking.Count >= MostWaiting)) return;
            job.Asked = Time.time;
            if (job.Pcm != null) Send(job);
            else _unpacking.Add((job, Task.Run(() => Audio.Unpack(job.Sound))));
        }

        private void Send(Job job)
        {
            // Too short to tell the language: trust what is known about this player.
            _language.TryGetValue(job.Player, out var known);
            job.LanguageKnown = known != null && job.Pcm.Length < 2 * Audio.Rate;
            job.Seconds = (float)job.Pcm.Length / Audio.Rate;
            int id = _number++;
            _jobs[id] = job;
            _worker.Add(id, job.Now, job.Pcm, job.LanguageKnown ? new[] { known } : Words.Languages, known);
            job.Pcm = null;
            job.Sound = null;
        }

        private void Update()
        {
            while (_worker != null && _worker.Replies.TryDequeue(out var reply)) Handle(reply);
            if (!_told && Listens) { _told = true; Plugin.Log.LogInfo("The speech recognizer is ready."); }
            for (int i = 0; i < _unpacking.Count; i++)
            {
                var (job, work) = _unpacking[i];
                if (!work.IsCompleted) continue;
                _unpacking.RemoveAt(i--);
                if (work.IsFaulted || _worker == null) continue;
                job.Pcm = work.Result;
                Send(job);
            }
        }

        private void Handle(Reply reply)
        {
            if (reply.Problem == null)
            {
                if (!_jobs.TryGetValue(reply.Id, out var job)) return; // the player has left
                _jobs.Remove(reply.Id);
                Understood(job, reply.Heard.Text, reply.Heard.Language, reply.Heard.Sure, reply.Heard.Laugh);
                return;
            }
            bool again = Listens && _crashes++ < 2; // one that did not even start will not do so next time
            _worker = null;
            _told = false;
            _jobs.Clear();
            _broken = !again;
            Plugin.Log.LogWarning("The speech recognizer stopped: " + reply.Problem + (again ? ". It starts again with the next phrase." : ". Mimics go by the situation only."));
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

        // ---- the recognizer

        private static string Libraries => Path.Combine(Plugin.Folder, "native");

        internal static bool NeedsModel => !ModelDownload.Complete;

        /// <summary>The model has arrived.</summary>
        internal void Retry()
        {
            _broken = false;
            _crashes = 0;
            if (_worker == null) Begin();
        }

        private void Begin()
        {
            if (!Plugin.UnderstandWords.Value) return;
            bool missing = !File.Exists(Path.Combine(Libraries, "whisper.dll"));
            if (!missing && Whisper.MissingRuntime() != null) { _broken = true; return; } // ModelDownload has told it
            if (missing || NeedsModel)
            {
                _broken = true; // until the download calls Retry
                Plugin.Log.LogInfo(missing ? "The folder 'native' is missing in the mod's folder. Mimics go by the situation only." : "The speech model is not here yet. Until then mimics go by the situation only.");
                return;
            }
            _worker = new Worker(Libraries, ModelDownload.Model, Plugin.CpuThreads.Value);
        }

        /// <summary>The player has left or does not want to be imitated any more.</summary>
        internal void Forget(string player)
        {
            _language.Remove(player);
            _heard.RemoveAll(h => h.Player == player);
            _unpacking.RemoveAll(u => u.Job.Player == player);
            foreach (int id in _jobs.Where(j => j.Value.Player == player).Select(j => j.Key).ToList()) _jobs.Remove(id);
        }

        /// <summary>The match is over. The recognizer ends, too, and frees its memory.</summary>
        internal void Stop()
        {
            _worker?.Stop();
            _worker = null;
            _told = _broken = false;
            _crashes = 0;
            _jobs.Clear();
            _heard.Clear();
            _language.Clear();
            _unpacking.Clear();
        }
    }
}
