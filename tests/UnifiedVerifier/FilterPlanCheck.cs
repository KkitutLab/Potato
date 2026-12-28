using System;
using System.Collections.Generic;
using Potato;
using Kind = Potato.FilterPlan.Kind;
using Act = Potato.FilterPlan.Act;
using Place = Potato.FilterPlan.Place;

internal sealed partial class VirtualFixture
{
    // Every chain of up to seven filters against a model of Unity's image effects. A picture is the list of filters that
    // changed it, one digit each. Null stands for an image whose contents nobody guarantees.
    static void FilterPlanCheck()
    {
        long chains = 0, stock = 0, drawn = 0;
        var kinds = new (Kind kind, int steps)[] { (Kind.Neutral, 0), (Kind.Plain, 0), (Kind.Local, 1), (Kind.Local, 2), (Kind.Head, 0), (Kind.Foreign, 0) };
        for (int count = 1; count <= 7; count++)
        {
            var pick = new int[count];
            while (true)
            {
                var chain = new FilterPlan.Pass[count];
                for (int i = 0; i < count; i++) chain[i] = new FilterPlan.Pass { Slot = i, Kind = kinds[pick[i]].kind, Steps = kinds[pick[i]].steps };
                for (int mode = 0; mode < 6; mode++)
                {
                    // The camera's image is the target, another image is, or the camera draws to the screen.
                    bool own = mode % 2 == 0, final = mode < 4, loop = mode < 2;
                    int draws = Run(chain, own, final, loop, out string wrong);
                    Check(wrong == null, $"{wrong}: {Name(chain)} own {own} final {final} loop {loop}");
                    Check(draws <= count, $"{draws} draws: {Name(chain)} own {own} final {final} loop {loop}");
                    if (mode != 0) continue;
                    chains++;
                    stock += count;
                    drawn += draws;
                    int least = Least(chain);
                    Check(least < 0 || draws == least, $"{draws} draws instead of {least}: {Name(chain)}");
                }
                int at = 0;
                while (at < count && ++pick[at] == kinds.Length) pick[at++] = 0;
                if (at == count) break;
            }
        }
        // A run never takes more steps than the shader has.
        var many = new FilterPlan.Pass[20];
        for (int i = 0; i < many.Length; i++) many[i] = new FilterPlan.Pass { Kind = Kind.Local, Steps = 1 };
        Check(Run(many, true, true, true, out string broken) == 3 && broken == null, "long run " + broken);
        Console.WriteLine($"{chains:N0} filter chains: {stock:N0} filters in {drawn:N0} draws PASS");
    }

    static string Name(FilterPlan.Pass[] chain) => string.Join(" ", Array.ConvertAll(chain, p => p.Kind + (p.Steps > 1 ? "2" : "")));

    // The draws that a chain without foreign effects needs when it ends on the image that it starts on. -1 for others.
    static int Least(FilterPlan.Pass[] chain)
    {
        int count = chain.Length, units = 0, steps = 0, real = 0;
        bool open = false;
        foreach (var p in chain)
        {
            if (p.Kind == Kind.Foreign) return -1;
            if (p.Kind == Kind.Neutral) continue;
            real++;
            if (open && p.Kind == Kind.Local && steps + p.Steps <= FilterPlan.Limit) { steps += p.Steps; continue; }
            units++;
            open = p.Kind >= Kind.Head;
            steps = p.Steps;
        }
        // One filter alone always draws. A single draw cannot read the image that it writes, so a second one follows.
        return count == 1 ? 1 : units == 1 ? 2 : units;
    }

    static int Run(FilterPlan.Pass[] chain, bool own, bool final, bool loop, out string wrong)
    {
        wrong = null;
        var passes = (FilterPlan.Pass[])chain.Clone();
        var plan = new FilterPlan { Own = own, Final = final, Loop = loop, Held = Place.First };
        // First, the target, our two images, then one image for every call.
        const int first = 0, others = 2;
        int target = loop ? first : 1, count = chain.Length, draws = 0;
        var images = new string[4 + count];
        images[first] = "";
        string expected = "";
        int source = first;
        for (int i = 0; i < count; i++)
        {
            int output = i == count - 1 && count > 1 ? target : 4 + i;
            string id = chain[i].Kind == Kind.Neutral ? "" : i + ",";
            expected += id;
            if (chain[i].Kind == Kind.Foreign)
            {
                plan.Held = Place.Unity;
                if (images[source] == null) { wrong = "effect " + i + " reads nothing"; return draws; }
                images[output] = images[source] + id;
                draws++;
            }
            else
            {
                var move = plan.Next(passes, i);
                int At(Place place, int unity) => place switch { Place.Unity => unity, Place.First => first, Place.Final => target, _ => others + (int)place };
                int from = At(move.From, source), to = At(move.To, output);
                if (move.Act == Act.Rest)
                {
                    if (i == count - 1 && from != output) { wrong = "the target stays empty"; return draws; }
                    if (chain[i].Kind != Kind.Neutral && !passes[i].Drawn) { wrong = "filter " + i + " is lost"; return draws; }
                }
                else
                {
                    if (from == to) { wrong = "filter " + i + " reads what it draws to"; return draws; }
                    if (images[from] == null) { wrong = "filter " + i + " reads nothing"; return draws; }
                    if (move.To >= Place.Own && move.To <= Place.Other && !own || move.To == Place.Final && !final) { wrong = "no such image"; return draws; }
                    string more = id;
                    if (move.Act == Act.Draw)
                        for (int k = i + 1; k < move.End; k++)
                            if (passes[k].Kind != Kind.Neutral)
                            {
                                if (passes[k].Kind != Kind.Local || passes[k].Drawn) { wrong = "filter " + k + " cannot join"; return draws; }
                                passes[k].Drawn = true;
                                more += k + ",";
                            }
                    images[to] = images[from] + more;
                    draws++;
                }
            }
            // Unity takes the source back. Only the camera's image is safe.
            if (source != first) images[source] = null;
            source = output;
        }
        int end = count == 1 ? source : target;
        if (images[end] != expected) wrong = $"shows {images[end] ?? "nothing"} instead of {expected}";
        return draws;
    }
}
