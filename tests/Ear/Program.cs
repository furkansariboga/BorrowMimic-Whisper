using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using BorrowMimic;

/// <summary>Reads recordings with the speech recognizer. Arguments: folder of the libraries, model file, threads, results of another recognizer or -, sound files.</summary>
internal static class Program
{
    private static short[] Wav(string path, out int rate)
    {
        var b = File.ReadAllBytes(path);
        rate = BitConverter.ToInt32(b, 24);
        int at = 12;
        while (BitConverter.ToUInt32(b, at) != 0x61746164) at += 8 + BitConverter.ToInt32(b, at + 4);
        var pcm = new short[Math.Min(BitConverter.ToInt32(b, at + 4), b.Length - at - 8) / 2];
        Buffer.BlockCopy(b, at + 8, pcm, 0, pcm.Length * 2);
        return pcm;
    }

    private static string Means(string text, string language, bool laugh)
    {
        var m = Words.Understand(text, language, laugh);
        return $"{m.Asks}/{string.Join(",", m.Says.OrderBy(s => s, StringComparer.Ordinal))}";
    }

    private static void Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        Words.Load(Path.Combine(AppContext.BaseDirectory, "words"), Console.WriteLine);
        var other = args[3] == "-" ? new Dictionary<string, JsonElement>() : File.ReadLines(args[3]).Select(l => JsonDocument.Parse(l).RootElement).ToDictionary(e => e.GetProperty("file").GetString());
        var clock = Stopwatch.StartNew();
        using var ear = new Whisper(args[0], args[1], int.Parse(args[2]));
        Console.WriteLine($"opened in {clock.Elapsed.TotalSeconds:0.0} s");
        int n = 0, same = 0, meant = 0;
        double time = 0, was = 0;
        foreach (var file in args.Skip(4))
        {
            string name = Path.GetFileNameWithoutExtension(file), expected = name.StartsWith("en") ? "en" : "tr";
            var pcm = Wav(file, out int rate);
            clock.Restart();
            var r = ear.Listen(pcm, rate, new[] { "en", "tr" }, expected);
            double took = clock.Elapsed.TotalSeconds;
            n++;
            time += took;
            string text = r.Text, old = "", oldMeans = "";
            if (other.TryGetValue(name, out var o)) { old = o.GetProperty("text").GetString(); oldMeans = Means(old, o.GetProperty("lang").GetString(), o.GetProperty("laugh").GetBoolean()); was += o.GetProperty("took").GetDouble(); }
            string means = Means(text, r.Language, r.Laugh);
            if (text == old) same++;
            if (means == oldMeans) meant++;
            Console.WriteLine($"{(means == oldMeans ? " " : "*")} {name} {took:0.00}s {r.Language} {r.Sure:0.00} {r.Odds:0.00} {r.Silence:0.00} | {text} | {old} | {means} | {oldMeans}");
        }
        Console.WriteLine($"{n} files, same words {same}, same meaning {meant}, {time / n:0.00} s each, before {was / n:0.00} s; memory {Process.GetCurrentProcess().PeakWorkingSet64 / 1e6:0} MB");
    }
}
