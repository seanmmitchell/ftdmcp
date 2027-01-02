using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Speech.Recognition;
using System.Speech.Synthesis;
using FtdMcp.Core;

namespace FtdMcp.Host;

[SupportedOSPlatform("windows")]
public static class Voice
{
    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);
    private static bool Held => (GetAsyncKeyState(0x77) & 0x8000) != 0; // F8

    public static Grammar GrammarFor(System.Globalization.CultureInfo culture)
    {
        var number = new Choices(Commands.Numbers.Skip(1).ToArray());
        var material = new Choices(Deck.Materials.Keys.ToArray());
        var row = new GrammarBuilder { Culture = culture };
        row.Append("extend this deck");
        row.Append(number);
        row.Append(new Choices("meter", "meters"));
        row.Append("forward in");
        row.Append(material);
        var deck = new GrammarBuilder { Culture = culture };
        deck.Append("deck");
        deck.Append(number);
        deck.Append("by");
        deck.Append(new Choices("one", "three", "five", "seven", "nine"));
        deck.Append(material);
        var resize = new GrammarBuilder { Culture = culture };
        resize.Append("make it");
        resize.Append(number);
        resize.Append(new Choices("meter", "meters"));
        resize.Append("instead", 0, 1);
        var controls = new GrammarBuilder { Culture = culture };
        controls.Append(new Choices("build it", "cancel", "inspect", "undo that", "make the bow longer",
            "approve this ship", "cancel live edit", "revoke editing"));
        var fleet = new GrammarBuilder { Culture = culture };
        fleet.Append(new Choices("build a new sleek", "build a new armored", "build a new fast",
            "build a sleek", "build an armored", "build a fast"));
        var classes = Catalog.Designs.Select(d => d.Class).Distinct().ToArray();
        fleet.Append(new Choices(classes));
        var adjust = new GrammarBuilder { Culture = culture };
        adjust.Append("make it");
        adjust.Append(new Choices("longer", "shorter", "wider", "narrower"));
        var group = new GrammarBuilder { Culture = culture };
        group.Append("build");
        group.Append(new Choices("two","three","four"));
        group.Append("new",0,1);
        group.Append(new Choices("sleek","armored","fast"));
        group.Append(new Choices(classes.Select(c => c + "s").ToArray()));
        var revise = new GrammarBuilder { Culture = culture };
        revise.Append("make ship");
        revise.Append(new Choices("one","two","three","four"));
        revise.Append(new Choices("longer","shorter","wider","narrower"));
        var root = new GrammarBuilder { Culture = culture };
        root.Append(new Choices(row, deck, resize, controls, fleet, adjust, group, revise));
        return new Grammar(root);
    }

    public static void Listen(BuilderConsole console, bool speak, CancellationToken stop)
    {
        try
        {
            var en = SpeechRecognitionEngine.InstalledRecognizers().FirstOrDefault(r => r.Culture.TwoLetterISOLanguageName == "en")
                ?? throw new InvalidOperationException("Install an English speech recognition pack in Windows.");
            using var engine = new SpeechRecognitionEngine(en);
            engine.LoadGrammar(GrammarFor(en.Culture));
            using var speaker = speak ? new SpeechSynthesizer() : null;
            Console.WriteLine("Voice ready | hold F8 while speaking, then release. Try 'build a new sleek cruiser'.");
            while (!stop.IsCancellationRequested)
            {
                while (!Held && !stop.WaitHandle.WaitOne(30)) { }
                if (stop.IsCancellationRequested) return;
                var capture = console.Capture();
                if (!capture.Ok)
                {
                    Console.Error.WriteLine(capture.Message);
                    speaker?.Speak(capture.Message);
                }
                else
                {
                    if (capture.Offer is EditOffer offer) Console.WriteLine(BuilderConsole.DescribeOffer(offer));
                    var result = Record(engine, stop);
                    if (stop.IsCancellationRequested) return;
                    if (result is { Confidence: >= 0.72f })
                    {
                        Console.WriteLine("Heard | " + result.Text);
                        var feedback = console.Run(result.Text, capture);
                        speaker?.Speak(feedback);
                    }
                    else
                    {
                        Console.WriteLine("Didn't catch that. Try again.");
                        speaker?.Speak("Please repeat.");
                    }
                }
                while (Held && !stop.WaitHandle.WaitOne(30)) { }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { Console.Error.WriteLine($"Voice unavailable | {e.GetBaseException().Message} Typed commands still work."); }
    }

    private static RecognitionResult? Record(SpeechRecognitionEngine engine, CancellationToken stop)
    {
        using var done = new ManualResetEventSlim();
        RecognitionResult? result = null;
        void Complete(object? _, RecognizeCompletedEventArgs e)
        {
            if (e.Error == null && !e.Cancelled) result = e.Result;
            done.Set();
        }
        engine.RecognizeCompleted += Complete;
        try
        {
            engine.SetInputToDefaultAudioDevice();
            engine.RecognizeAsync(RecognizeMode.Single);
            var end = Environment.TickCount64 + 10000;
            while (Held && Environment.TickCount64 < end && !done.Wait(25, stop)) { }
            if (!done.IsSet) engine.RecognizeAsyncStop();
            if (!done.Wait(2000, stop)) throw new TimeoutException("Speech recognizer timed out.");
            return result;
        }
        finally
        {
            engine.RecognizeCompleted -= Complete;
            engine.SetInputToNull();
        }
    }
}
