using System;
using System.Collections.Generic;
using System.Linq;
using BorrowMimic;

// Tests of the rules that choose a phrase, without the game: dotnet run --project tests/Choice
internal static class Program
{
    private static int _failed, _number;

    private static void Check(string what, bool ok) { Console.WriteLine((ok ? "ok    " : "FAIL  ") + what); if (!ok) _failed++; }

    private static Clip Say(Memory memory, Cue before, Cue during, Cue after = 0, float at = 0f, float seconds = 2f, byte loud = 1, int monster = 0, int thing = 0, string who = "a", params int[] witnesses)
    {
        var clip = new Clip { Owner = who, Number = _number++, Seconds = seconds, At = at, Witnesses = witnesses, Sound = new byte[5],
            Scene = new Scene { Before = before, During = during, After = after, Loud = loud, Monster = monster, Thing = thing } };
        memory.Add(clip);
        return clip;
    }

    private static Scene Now(Cue before, Cue during, int monster = 0) => new Scene { Before = before, During = during, Monster = monster };
    private static readonly int[] Nobody = new int[0];

    private static Meaning Tr(string text, bool laugh = false) => Words.Understand(text, "tr", laugh);
    private static Meaning En(string text) => Words.Understand(text, "en", false);

    private static void Understanding()
    {
        var problems = new List<string>();
        Words.Load(System.IO.Path.Combine(AppContext.BaseDirectory, "words"), problems.Add);
        Check("word files are fine: " + string.Join("; ", problems), problems.Count == 0 && Words.Languages.SequenceEqual(new[] { "en", "tr" }));
        foreach (var (text, wanted) in new[] { ("Neredesin?", "where"), ("Buraya gelsene.", "come"), ("Sen gerçek misin?", "real"), ("Bir şey buldun mu?", "show"), ("İz çabuk iğil.", "crouch"), ("Zıpla sana bir.", "jump"),
            ("Feneri'ni kapat.", "light"), ("Beni bekle.", "wait"), ("Ne kadar para topladık?", "money"), ("İyi misin sen?", "okay"), ("Oğlum neredesiniz?", "where"), ("Tiplar mısın?", "jump"), ("Dur bir dakika!", "wait"),
            ("Bu oda boş gibi.", null), ("Merdivenlerin orada bir kapı daha vardı.", null), ("Yardım edin!", "help"), ("Geldiniz mi?", "yesno") })
            Check($"tr '{text}' asks {wanted ?? "nothing"} ({Tr(text).Asks})", Tr(text).Asks == wanted);
        foreach (var (text, wanted) in new[] { ("Where are you?", "where"), ("Come over here.", "come"), ("Are you real?", "real"), ("Did you find anything?", "show"), ("Crouch down, quick.", "crouch"), ("Can you jump?", "jump"),
            ("Turn off your light.", "light"), ("Wait for me.", "wait"), ("How much money do we have?", "money"), ("Are you okay?", "okay"), ("This room looks empty.", null) })
            Check($"en '{text}' asks {wanted ?? "nothing"} ({En(text).Asks})", En(text).Asks == wanted);
        foreach (var (meaning, kind) in new[] { (Tr("Buradayım!"), "here"), (Tr("Geliyorum bekle."), "coming"), (Tr("Tamam."), "ok"), (Tr("Evet."), "yes"), (Tr("Yok ya."), "no"), (Tr("İyiyim sen?"), "fine"), (Tr("Canım az."), "ill"), (Tr("Üst kattayım."), "here"),
            (Tr("Bilmiyorum ki."), "unknown"), (Tr("Kimse yok mu?"), "alone"), (Tr("Rica ederim."), "welcome"), (En("I'm over here."), "here"), (En("I'm coming!"), "coming"), (En("Okay."), "ok"), (En("I don't know."), "unknown"), (En("Yeah."), "yes") })
            Check($"'{meaning.Text}' says {kind} ({string.Join(",", meaning.Says)})", meaning.Says.Contains(kind));
        Check("a phrase about mimics", Tr("Bu mimic lan!").Telling && En("That is the fake one").Telling && !Tr("Buradayım").Telling);

        const Cue T = Cue.Together;
        var m = new Memory(1);
        Clip Add(string text, string to = null) { var c = Say(m, to == null ? T : T | Cue.Voices, T); c.Meaning = Tr(text); c.AskedThen = to == null ? null : Tr(to); return c; }
        var small = Add("Bu oda boş gibi");
        var ok = Add("Tamam");
        var here = Add("Buradayım");
        var kitchen = Add("Mutfağın yanı", "Neredesin sen?");
        var coming = Add("Geliyorum");
        var tell = Add("Mimic buradayım diyor");
        var wait = Add("Beni bekle");
        Clip Ask(string text, float at) => m.PickAnswer("a", Tr(text), Now(T | Cue.Voices, T), Nobody, at);
        var first = Ask("Neredesin?", 100f);
        var second = Ask("Neredesin ya?", 110f);
        Check("where: what was really answered to that, or 'here'", new[] { first, second }.OrderBy(c => c.Number).SequenceEqual(new[] { here, kitchen }));
        Check("wait: okay", Ask("Bekle!", 120f) == ok);
        Check("come: coming", Ask("Buraya gel", 130f) == coming);
        Check("how much money: nobody has said anything about that", Ask("Ne kadar para topladık?", 140f) == null);
        Check("the same answer again after three minutes, not sooner", Ask("Bekle!", 200f) != ok && Ask("Bekle!", 320f) == ok);
        Check("never what gives it away", tell.Uses == 0 && Enumerable.Range(0, 30).All(i => m.Pick("a", Now(T, T), Nobody, 2000f + i * 700f, "smalltalk") != tell));
        for (int i = 0; i < 30; i++) foreach (var c in m.Of("a")) { c.LastUsed = -9999f; c.Uses = 0; }
        var lost = Say(m, Cue.Alone, Cue.Alone); lost.Meaning = Tr("Bu oda boş");
        var call = Say(m, Cue.Alone, Cue.Alone); call.Meaning = Tr("Neredesiniz?");
        Check("a call: the phrase that calls", m.Pick("a", Now(T, T), Nobody, 9000f, "call") == call);
        Check("without a recognizer no answer by meaning", new Memory(1).PickAnswer("a", Tr("Bekle"), Now(T, T), Nobody, 100f) == null);
    }

    private static int Main()
    {
        const Cue T = Cue.Together, A = Cue.Alone;

        var m = new Memory(1);
        var calm = Say(m, T, T);
        var ouch = Say(m, T | Cue.Hurt, T | Cue.Monster, loud: 2);
        var lost = Say(m, A, A, T | Cue.Voices, loud: 2);
        var owl = Say(m, T, T | Cue.Monster, monster: 7);
        var other = Say(m, T, T | Cue.Monster, monster: 8);
        var answer = Say(m, T | Cue.Voices, T, seconds: 1f);
        var vase = Say(m, T | Cue.Grab | Cue.Carry, T | Cue.Carry, thing: 5);
        Check("hurt: what was said when hurt", m.Pick("a", Now(T, T | Cue.Hurt), Nobody, 100f, "hurt") == ouch);
        Check("hurt: never twice within ten minutes, rather silence", m.Pick("a", Now(T, T | Cue.Hurt), Nobody, 130f, "hurt") == null);
        Check("hurt: again after that", m.Pick("a", Now(T, T | Cue.Hurt), Nobody, 800f, "hurt") == ouch);
        Check("monster: the phrase about the same kind", m.Pick("a", Now(T, T | Cue.Monster, 7), Nobody, 100f, "monster") == owl);
        Check("reply: something said in reply", m.Pick("a", Now(T | Cue.Voices, T), Nobody, 100f, "reply") == answer);
        Check("small talk: nothing about monsters, loot or pain", m.Pick("a", Now(T, T), Nobody, 100f, "smalltalk") == calm);
        Check("call from hiding: what was said alone, although a player is near", m.Pick("a", Now(T, T | Cue.Dark), Nobody, 100f, "call", "alone") == lost);
        Check("loot: also when only the player next to it carries something", m.Pick("a", Now(T, T), Nobody, 100f, "loot") == vase);
        Check("broke: nobody ever said anything about that, so silence", m.Pick("a", Now(T, T | Cue.Broke), Nobody, 100f, "broke") == null);
        Check("unknown player", m.Pick("b", Now(T, T), Nobody, 100f, "smalltalk") == null && m.Pick(null, Now(T, T), Nobody, 100f, "smalltalk") == null);

        m = new Memory(1);
        Say(m, T, T, at: 100f);
        Check("no echo", m.Pick("a", Now(T, T), Nobody, 120f, "smalltalk") == null);
        Check("later it is fine", m.Pick("a", Now(T, T), Nobody, 150f, "smalltalk") != null);

        m = new Memory(1);
        var heard = Say(m, T, T, witnesses: new[] { 3 });
        Check("not to somebody who has just heard the real one", m.Pick("a", Now(T, T), new[] { 3 }, 60f, "smalltalk") == null);
        Check("but to somebody else", m.Pick("a", Now(T, T), new[] { 2 }, 60f, "smalltalk") == heard);

        m = new Memory(1);
        ouch = Say(m, T | Cue.Hurt | Cue.Truck, T | Cue.Truck);
        lost = Say(m, A | Cue.Truck, A | Cue.Truck);
        Check("hurt somewhere else and alone: still cries out", m.Pick("a", Now(A | Cue.Dark, A | Cue.Dark | Cue.Hurt), Nobody, 100f, "hurt") == ouch);
        Check("alone somewhere else", m.Pick("a", Now(A | Cue.Dark, A | Cue.Dark), Nobody, 100f, "alone") == lost);
        Check("no cry of pain because of a mere monster", m.Pick("a", Now(T, T | Cue.Monster), Nobody, 900f, "monster", "scared") == null);

        m = new Memory(1);
        var scream = Say(m, T | Cue.Monster, T | Cue.Run, loud: 2, witnesses: new[] { 3 });
        calm = Say(m, T, T);
        lost = Say(m, A, A);
        Check("monster chases: a scream, also to those who heard it", m.Pick("a", Now(T, T), new[] { 3 }, 10f, "chase", "taunt") == scream);
        Check("then anything rather than silence", m.Pick("a", Now(T, T), new[] { 3 }, 15f, "chase", "taunt") != null);
        m.Find("a", lost.Number).LastUsed = -9999f;
        Check("monster searches: what was said alone", m.Pick("a", Now(T, T), Nobody, 20f, "search", "taunt") == lost);
        ouch = Say(m, T | Cue.Hurt, T);
        Check("or what was said in pain", m.Pick("a", Now(A, A), Nobody, 20f, "plead", "taunt") == ouch);
        Check("the scream again a minute later", m.Pick("a", Now(T, T), Nobody, 75f, "chase", "taunt") == scream);

        m = new Memory(1);
        for (int i = 0; i < 12; i++) Say(m, T, T);
        var said = Enumerable.Range(0, 12).Select(i => m.Pick("a", Now(T, T), Nobody, 100f + i, "smalltalk")).ToList();
        Check("twelve phrases, no repeat", said.All(c => c != null) && said.Distinct().Count() == 12 && m.Pick("a", Now(T, T), Nobody, 120f, "smalltalk") == null);

        m = new Memory(1);
        var met = Say(m, A, T | Cue.Met);
        Say(m, T, T);
        Check("greeting", m.Pick("a", Now(A, T | Cue.Met), Nobody, 100f, "greet", "smalltalk") == met);
        Check("before it transforms anything will do", m.Pick("a", Now(T, T), Nobody, 100f, "break") != null);
        m.Forget("a");
        Check("forgotten", m.Count("a") == 0 && m.Pick("a", Now(T, T), Nobody, 999f, "break") == null);

        m = new Memory(1);
        for (int i = 0; i < Memory.MostPerPlayer + 50; i++) Say(m, T, T);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < 1000; i++) m.Pick("a", Now(T, T), Nobody, 100f + i, "smalltalk", "follow");
        Check($"at most {Memory.MostPerPlayer} phrases, {clock.Elapsed.TotalMilliseconds / 1000:0.00} ms for a choice", m.Count("a") == Memory.MostPerPlayer && clock.ElapsedMilliseconds < 1500);

        var diary = new Diary();
        for (float t = 0f; t < 20f; t += 0.2f)
            diary.Note(t, (t < 8f ? A : T) | (t > 7.9f && t < 8.1f ? Cue.Met : 0) | (t > 13f && t < 14f ? Cue.Voices : 0) | (t > 17f ? Cue.Hurt : 0), t > 15f ? 9 : 0, 0);
        var scene = diary.Cut(10f, 12f);
        Check("before, meanwhile, after", scene.Before == (A | T | Cue.Met) && scene.During == T && scene.WasAnswered && !scene.IsReply && (scene.After & Cue.Hurt) == 0 && scene.Monster == 0);
        var bytes = new List<byte>();
        scene.Write(bytes);
        var copy = Scene.Read(bytes.ToArray(), 0);
        Check("the same after the network", bytes.Count == Scene.Size && copy.Before == scene.Before && copy.During == scene.During && copy.After == scene.After && copy.Loud == scene.Loud);
        Check("the same number for a name everywhere", Scene.Kind("Duck") == Scene.Kind("Duck") && Scene.Kind("Duck") != Scene.Kind("Robe") && Scene.Kind("") == 0);
        Check("every occasion the mimic uses is known", new[] { "greet", "follow", "smalltalk", "reply", "chat", "alone", "call", "monster", "scared", "hurt", "loot", "broke", "stare", "lowhealth", "lure", "hurry", "astray_truck", "astray_far", "break", "reveal", "chase", "strike", "search", "plead", "taunt" }.All(Memory.Wishes.ContainsKey));

        Understanding();
        Console.WriteLine(_failed == 0 ? "all passed" : _failed + " FAILED");
        return _failed;
    }
}
