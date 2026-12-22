using System.Text;
using GuitarTrainer.Core;
using GuitarTrainer.Core.Analysis;
using GuitarTrainer.Core.Audio;
using GuitarTrainer.Core.Dsp;
using NAudio.Wave;

Console.OutputEncoding = Encoding.UTF8;

return args switch
{
    ["selftest"] => SelfTest.Run(null),
    ["selftest", var part] => SelfTest.Run(part),
    ["bench"] => Bench.Run("all"),
    ["bench", var part] => Bench.Run(part),
    ["bench", var c, var k] => Bench.Detail(int.Parse(c), int.Parse(k)),
    ["make-demo"] => MakeDemo(),
    ["analyze", var file, ..] => Analyze(file, args.Contains("--print"), args.Contains("--guitar")),
    ["tab", var file, ..] => Tab(file, args.Contains("--easy"), ShiftArg(args)),
    ["input-test"] => InputDiag.Run(),
    ["play-test", var file] => PlayTest(file),
    ["play-test", var file, "--quiet"] => PlayTest(file, quiet: true),
    ["monitor-test"] => MonitorTest(),
    ["duplex-test"] => DuplexTest(),
    ["pitch-log"] => PitchLog(6),
    ["pitch-log", var sec] => PitchLog(int.TryParse(sec, out var s) ? s : 6),
    _ => Usage(),
};

static int MonitorTest()
{
    // 入力 → エフェクターボード → 出力デバイスの経路を、無音の信号で通す(音は出ない)
    int bad = 0;
    foreach (int sr in new[] { 44100, 48000 })
    {
        using var m = new MonitorEngine();
        m.Board.Apply(GuitarTrainer.Core.Audio.Effects.PedalBoard.Presets[^1]);
        m.Start(sr, null);
        var block = new float[sr / 100];
        for (int i = 0; i < 100; i++) { m.Feed(block, block.Length); Thread.Sleep(10); }
        Console.WriteLine($"{sr}Hz ステレオ → {m.Info} 出力ピーク {m.Board.OutPeak:F4}");
        if (!m.Running || m.Board.OutPeak > 0.001) bad++;
    }
    Console.WriteLine(bad == 0 ? "OK" : "NG");
    return bad;
}

static int PitchLog(int seconds)
{
    // 実弾きのピッチ検出ログ。オクターブ挙動(E4基準)の実機確認用。
    using var input = new InputEngine();
    var ixo = InputEngine.Devices().FirstOrDefault(d => d.Name.Contains("IXO"));
    input.Start(ixo.Id);
    Console.WriteLine($"入力: {input.DeviceName}({input.ModeInfo})— {seconds}秒間、弾いた音を記録します。どうぞ!");
    long t0 = Environment.TickCount64;
    long lastAt = 0;
    while (Environment.TickCount64 - t0 < seconds * 1000L)
    {
        var d = input.Latest;
        if (d.AtMs != lastAt && d.F0 > 0)
        {
            lastAt = d.AtMs;
            double m = GuitarTrainer.Core.Analysis.MusicNames.HzToMidi(d.F0);
            Console.WriteLine($"{(d.AtMs - t0) / 1000.0,6:F2}s  {d.F0,7:F1}Hz  " +
                              $"{GuitarTrainer.Core.Analysis.MusicNames.NoteName((int)Math.Round(m)),-4}" +
                              $"  clarity={d.Clarity:F2}  rms={d.Rms:F3}");
        }
        Thread.Sleep(5);
    }
    return 0;
}

static int DuplexTest()
{
    // IXO12 の入力(キャプチャ)と出力(レンダー)を同時に開けるか、
    // 開く順番・キャプチャ方式の組み合わせで総当たりする。出力は無音。
    using var en = new NAudio.CoreAudioApi.MMDeviceEnumerator();
    var capDev = en.EnumerateAudioEndPoints(
            NAudio.CoreAudioApi.DataFlow.Capture, NAudio.CoreAudioApi.DeviceState.Active)
        .FirstOrDefault(d => d.FriendlyName.Contains("IXO"));
    var renDev = en.EnumerateAudioEndPoints(
            NAudio.CoreAudioApi.DataFlow.Render, NAudio.CoreAudioApi.DeviceState.Active)
        .FirstOrDefault(d => d.FriendlyName.Contains("IXO"));
    Console.WriteLine($"IN : {capDev?.FriendlyName ?? "IXO12 見つからず"}");
    Console.WriteLine($"OUT: {renDev?.FriendlyName ?? "IXO12 見つからず"}");
    if (capDev == null || renDev == null) return 1;
    Console.WriteLine($"IN MixFormat : {capDev.AudioClient.MixFormat}");
    Console.WriteLine($"OUT MixFormat: {renDev.AudioClient.MixFormat}");
    var mm = DuplexGuard.CheckMismatch(capDev.ID, renDev.ID);
    Console.WriteLine(mm == null
        ? "DuplexGuard: 問題なし(同時使用できるはず)"
        : $"DuplexGuard: レート不一致検出 → {mm.Physical}: IN {mm.InRate}Hz / OUT {mm.OutRate}Hz");

    foreach (bool captureFirst in new[] { true, false })
    {
        foreach (var (evs, buf) in new[] { (true, 20), (false, 50) })
        {
            string label = $"{(captureFirst ? "入力→出力" : "出力→入力")} cap(evs={(evs ? 1 : 0)},{buf}ms)+WasapiOut(shared,150)";
            NAudio.CoreAudioApi.WasapiCapture? cap = null;
            WasapiOut? ren = null;
            try
            {
                long bytes = 0;
                void MakeCap()
                {
                    cap = new NAudio.CoreAudioApi.WasapiCapture(capDev, evs, buf);
                    cap.DataAvailable += (_, e) => Interlocked.Add(ref bytes, e.BytesRecorded);
                    cap.StartRecording();
                }
                void MakeRen()
                {
                    ren = new WasapiOut(
                        renDev, NAudio.CoreAudioApi.AudioClientShareMode.Shared, true, 150);
                    ren.Init(new SilenceProvider(WaveFormat.CreateIeeeFloatWaveFormat(44100, 2)));
                    ren.Play();
                }
                if (captureFirst) { MakeCap(); MakeRen(); } else { MakeRen(); MakeCap(); }
                Thread.Sleep(800);
                bool renOk = ren!.PlaybackState == PlaybackState.Playing;
                long got = Interlocked.Read(ref bytes);
                Console.WriteLine($"  {(got > 0 && renOk ? "OK" : "NG")}  {label} → 入力受信={got}B, 出力={ren.PlaybackState}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"  NG  {label}: 0x{ex.HResult:X8} {ex.Message.Split('\n')[0]}");
            }
            finally
            {
                try { cap?.StopRecording(); } catch { }
                cap?.Dispose();
                try { ren?.Stop(); } catch { }
                ren?.Dispose();
            }
        }
    }

    // 排他モード出力を入力側レート(44.1k)に合わせて開けるか
    Console.WriteLine("== 排他モード出力(入力と同レート)+ 共有キャプチャ");
    foreach (var fmt in new[]
    {
        WaveFormat.CreateIeeeFloatWaveFormat(44100, 2),
        new WaveFormat(44100, 24, 2),
        new WaveFormat(44100, 16, 2),
        new WaveFormat(48000, 24, 2),
        new WaveFormat(48000, 16, 2),
    })
    {
        NAudio.CoreAudioApi.WasapiCapture? cap = null;
        WasapiOut? ren = null;
        try
        {
            long bytes = 0;
            cap = new NAudio.CoreAudioApi.WasapiCapture(capDev, true, 20);
            cap.DataAvailable += (_, e) => Interlocked.Add(ref bytes, e.BytesRecorded);
            cap.StartRecording();
            ren = new WasapiOut(renDev, NAudio.CoreAudioApi.AudioClientShareMode.Exclusive, true, 150);
            ren.Init(new SilenceProvider(fmt));
            ren.Play();
            Thread.Sleep(800);
            Console.WriteLine($"  {(Interlocked.Read(ref bytes) > 0 && ren.PlaybackState == PlaybackState.Playing ? "OK" : "NG")}" +
                              $"  排他 {fmt} → 入力受信={Interlocked.Read(ref bytes)}B, 出力={ren.PlaybackState}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"  NG  排他 {fmt}: 0x{ex.HResult:X8} {ex.Message.Split('\n')[0]}");
        }
        finally
        {
            try { cap?.StopRecording(); } catch { }
            cap?.Dispose();
            try { ren?.Stop(); } catch { }
            ren?.Dispose();
        }
    }

    // WinMM 入力 + WASAPI 出力 / WASAPI 入力 + WinMM 出力 も確認
    Console.WriteLine("== 混成(WinMM 入力 + WasapiOut 出力)");
    {
        WaveInEvent? wi = null;
        WasapiOut? ren = null;
        try
        {
            int devNo = -1;
            for (int i = 0; i < WaveInEvent.DeviceCount; i++)
                if (WaveInEvent.GetCapabilities(i).ProductName.Contains("IXO")) { devNo = i; break; }
            long bytes = 0;
            wi = new WaveInEvent { DeviceNumber = devNo, WaveFormat = new WaveFormat(44100, 16, 2), BufferMilliseconds = 30 };
            wi.DataAvailable += (_, e) => Interlocked.Add(ref bytes, e.BytesRecorded);
            wi.StartRecording();
            ren = new WasapiOut(
                renDev, NAudio.CoreAudioApi.AudioClientShareMode.Shared, true, 150);
            ren.Init(new SilenceProvider(WaveFormat.CreateIeeeFloatWaveFormat(44100, 2)));
            ren.Play();
            Thread.Sleep(800);
            Console.WriteLine($"  {(Interlocked.Read(ref bytes) > 0 && ren.PlaybackState == PlaybackState.Playing ? "OK" : "NG")}" +
                              $"  WinMM入力+WasapiOut → 入力受信={Interlocked.Read(ref bytes)}B, 出力={ren.PlaybackState}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"  NG  WinMM入力+WasapiOut: 0x{ex.HResult:X8} {ex.Message.Split('\n')[0]}");
        }
        finally
        {
            try { wi?.StopRecording(); } catch { }
            wi?.Dispose();
            try { ren?.Stop(); } catch { }
            ren?.Dispose();
        }
    }
    return 0;
}

static int PlayTest(string file, bool quiet = false)
{
    // 再生フリーズ(ロック順序逆転)の再現テスト:
    // UI スレッド相当の高頻度 Position ポーリングと再生スレッドを同時に走らせ、
    // 途中で変速・シークも行う。デッドロックすればここでハングする。
    using var player = new Player { Volume = quiet ? 0f : 0.2f };
    player.Load(file);
    Console.WriteLine($"長さ {player.Duration:F1}s / 出力 {player.OutputInfo}");
    player.Play();
    var sw = System.Diagnostics.Stopwatch.StartNew();
    double pos = 0;
    bool pitched = false, rateChanged = false, seeked = false, diag1 = false, diag2 = false;
    while (sw.Elapsed.TotalSeconds < 4)
    {
        pos = player.Position;   // 毎フレーム相当(5ms間隔 ≒ 200Hz)
        if (!diag1 && sw.ElapsedMilliseconds > 600)
        {
            diag1 = true;
            Console.WriteLine($"  0.6s: {player.DebugPosition()}");
        }
        if (!diag2 && sw.ElapsedMilliseconds > 3200)
        {
            diag2 = true;
            Console.WriteLine($"  3.2s: {player.DebugPosition()}");
        }
        if (!rateChanged && sw.ElapsedMilliseconds > 1500)
        {
            player.Rate = 0.7;
            rateChanged = true;
            Console.WriteLine($"  1.5s: 変速 0.7x(位置 {pos:F2}s)");
        }
        if (!seeked && sw.ElapsedMilliseconds > 2500)
        {
            player.Seek(1.0);
            seeked = true;
            Console.WriteLine($"  2.5s: シーク → 1.0s");
        }
        if (!pitched && sw.ElapsedMilliseconds > 3000)
        {
            double was = player.Position;
            player.PitchSemitones = 3;
            pitched = true;
            Console.WriteLine($"  3.0s: 移調 +3(位置 {was:F2}s → {player.Position:F2}s)");
        }
        Thread.Sleep(5);
    }
    player.Pause();
    Console.WriteLine($"4秒間フリーズなしで完走(最終位置 {pos:F2}s)→ OK");
    return 0;
}

static int Usage()
{
    Console.WriteLine("""
        GuitarTrainer.Cli — 解析エンジンの自己検証・デモ・単体実行

          selftest [部分名]         合成波で DSP/解析部品を自己検証(部分名: base / theory / scales / keys /
                                    transpose / pitchshift / transcribe / tab / import / judge / chordjudge /
                                    lessons / lessonaudio / technique / strum / progress /
                                    drives / modulation / dynamics / space / board)
          make-demo                 songs/demo_cgaf.wav を合成(正解進行 C G Am F ×2)
          bench [fingering|tune-cases|holdout]  12 キー×音域で採譜と運指の精度を測る
          bench <ケース番号> <半音>  1 ケースの正解と検出を並べて表示
          analyze <file> [--print] [--guitar]  音源を解析して cache/<name>.json へ
                                    (--guitar: 低音弦も含むギター単音として採譜)
          tab <file> [--easy] [--shift=半音]  解析結果(キャッシュ優先)を ASCII TAB で表示
          input-test                入力デバイスの WASAPI/WinMM 総当たり診断
          monitor-test              入力→エフェクター→出力デバイスの経路を無音で確認
          duplex-test               IXO12 の入出力同時オープン診断
          play-test <file> [--quiet]  再生エンジンのフリーズ再現テスト(変速・シーク・移調)
          pitch-log [秒]            実弾きのピッチ検出ログ(オクターブ挙動の確認)
        """);
    return 1;
}

static int MakeDemo()
{
    var path = DemoSong.Create();
    Console.WriteLine($"→ {path}(正解進行: {string.Join(" ", DemoSong.Progression)})");
    return 0;
}

static int ShiftArg(string[] args) =>
    args.FirstOrDefault(a => a.StartsWith("--shift=")) is { } a && int.TryParse(a[8..], out int k) ? k : 0;

static int Analyze(string file, bool print, bool guitar)
{
    var sw = System.Diagnostics.Stopwatch.StartNew();
    var result = SongAnalyzer.Analyze(file,
        (r, msg) => Console.WriteLine($"[{r * 100,5:F1}%] {msg}"),
        guitar ? TranscribeTarget.Guitar : TranscribeTarget.Melody);
    var cachePath = ProjectPaths.CachePathFor(Path.GetFileName(file));
    File.WriteAllText(cachePath, result.ToJson());
    Console.WriteLine($"→ {cachePath}({sw.Elapsed.TotalSeconds:F1}秒)");

    if (print)
    {
        Console.WriteLine($"\nテンポ: {result.Tempo} BPM / {result.Duration}秒 / " +
                          $"ノート {result.Notes.Count} 個 / 調 {TabWriter.KeyText(result)} / " +
                          $"チューニング {result.TuningCents:+0;-0;0} セント");
        Console.WriteLine("コード進行:");
        foreach (var c in result.Chords)
            Console.WriteLine($"  {c.Start,7:F2}-{c.End,7:F2}  {c.Label}");
        Console.WriteLine("メロディー先頭 12 音:");
        foreach (var n in result.Notes.Take(12))
            Console.WriteLine($"  {n.T,7:F2}  {n.Name,-4} {6 - n.StringIndex}弦 " +
                              $"{n.Fret}f  ポジション {n.Hand}-{n.Hand + 3}f " +
                              $"{ChordShapes.FingerNames[n.Finger]}  ({n.D:F2}s)");
    }
    return 0;
}

static int Tab(string file, bool easy, int shift)
{
    var result = SongAnalyzer.AnalyzeCached(Path.GetFileName(file),
        (r, msg) => { if (r >= 1.0) Console.WriteLine($"[{msg}]"); });
    if (easy) result = DifficultyFilter.Apply(result, Difficulty.Easy);
    PrintTab(Transposer.Apply(result, shift));
    return 0;
}

/// <summary>
/// 運指の統計 + ASCII TAB(TabWriter)。
/// 運指の現実味(移動の回数・タイミング)を目視と統計で確認する。
/// </summary>
static void PrintTab(AnalysisResult r)
{
    var notes = r.Notes;
    var segs = FretboardMapper.Segments(notes);
    int fast = 0, maxShift = 0;
    for (int i = 1; i < segs.Count; i++)
    {
        if (notes[segs[i].First].T - notes[segs[i - 1].Last].T < 0.2) fast++;
        maxShift = Math.Max(maxShift, Math.Abs(segs[i].Hand - segs[i - 1].Hand));
    }
    Console.WriteLine($"{r.File}: テンポ {r.Tempo} BPM / ノート {notes.Count} 個 / " +
                      $"ポジション区間 {segs.Count}(移動 {Math.Max(0, segs.Count - 1)} 回、" +
                      $"うち 0.2 秒未満 {fast} 回、最大 {maxShift} フレット)");
    Console.WriteLine("ポジション分布(人差し指のフレット: ノート数): " + string.Join("  ",
        notes.GroupBy(n => n.Hand).OrderBy(g => g.Key).Select(g => $"{g.Key}f:{g.Count()}")));
    Console.WriteLine("区間: " + string.Join(" → ", segs.Take(40).Select(s =>
        $"{s.Start:F1}s {s.Hand}-{s.Pinky}f×{s.Last - s.First + 1}")) +
        (segs.Count > 40 ? " …" : ""));
    Console.WriteLine();

    Console.WriteLine(TabWriter.Write(r));
}

/// <summary>測定ツールを正解既知の合成波で自己検証する。</summary>
static class SelfTest
{
    static int _failed;

    /// <summary>part=null で全部。"base" で従来分、または SelfTestKeys.Parts の名前で一部だけ。</summary>
    public static int Run(string? part)
    {
        if (part is null or "base") Base();
        if (part != "base")
        {
            SelfTestKeys.Run(Check, part);
            SelfTestLessons.Run(Check, part);
            SelfTestPedals.Run(Check, part);
        }
        Console.WriteLine(_failed == 0 ? "\nすべて OK" : $"\nNG {_failed} 件");
        return _failed == 0 ? 0 : 1;
    }

    static void Base()
    {
        TestFft();
        TestMpm();
        TestChroma();
        TestSlidingMedian();
        TestStftRoundtrip();
        TestWsola();
        TestAnalysisConstraints();
        TestChordShapes();
        TestFretboardMapper();
        TestDifficultyFilter();
        TestAmp();
        TestGuide();
    }

    static void Check(bool ok, string name, string detail = "")
    {
        Console.WriteLine($"  [{(ok ? "OK" : "NG")}] {name} {detail}");
        if (!ok) _failed++;
    }

    static float[] Sine(double freq, int sr, int n, double amp = 0.5)
    {
        var y = new float[n];
        for (int i = 0; i < n; i++)
            y[i] = (float)(amp * Math.Sin(2 * Math.PI * freq * i / sr));
        return y;
    }

    static void TestFft()
    {
        Console.WriteLine("FFT:");
        var rng = new Random(1);
        int n = 1024;
        var re = new double[n];
        var im = new double[n];
        var orig = new double[n];
        for (int i = 0; i < n; i++) { re[i] = orig[i] = rng.NextDouble() - 0.5; }
        Fft.Forward(re, im);
        Fft.Inverse(re, im);
        double err = 0;
        for (int i = 0; i < n; i++) err = Math.Max(err, Math.Abs(re[i] - orig[i]));
        Check(err < 1e-9, "往復誤差", $"max={err:E1}");

        var s = Sine(440, 44100, 4096);
        var re2 = new double[4096];
        var im2 = new double[4096];
        for (int i = 0; i < 4096; i++) re2[i] = s[i];
        Fft.Forward(re2, im2);
        int peak = 0;
        double pm = 0;
        for (int i = 1; i < 2048; i++)
        {
            double m = re2[i] * re2[i] + im2[i] * im2[i];
            if (m > pm) { pm = m; peak = i; }
        }
        double peakHz = peak * 44100.0 / 4096;
        Check(Math.Abs(peakHz - 440) < 11, "440Hz 正弦波のピーク bin", $"{peakHz:F1}Hz");
    }

    static void TestMpm()
    {
        Console.WriteLine("MPM ピッチ検出:");
        foreach (var (freq, tol) in new[] { (82.41, 1.0), (440.0, 1.0), (659.26, 2.0) })
        {
            var det = new PitchDetectorMpm(48000);
            var (f0, clarity, _) = det.Detect(Sine(freq, 48000, 2048));
            Check(Math.Abs(f0 - freq) < tol && clarity > 0.9,
                  $"{freq}Hz 正弦波", $"→ {f0:F2}Hz (clarity {clarity:F2})");
        }
        var det2 = new PitchDetectorMpm(48000);
        var (f0s, _, rms) = det2.Detect(new float[2048]);
        Check(f0s == 0 && rms < 0.001, "無音 → 検出なし");

        // 倍音を含む撥弦(Karplus-Strong)で開放弦6本 —— オクターブ健全性の検証
        Console.WriteLine("MPM 撥弦(倍音入り・開放弦、frame=2048):");
        foreach (int midi in MusicNames.OpenStrings)
        {
            double freq = MusicNames.MidiToHz(midi);
            var y = DemoSong.RenderPluck(freq, 0.6);   // 44100Hz
            var span = new ReadOnlySpan<float>(y, 8820, 2048);   // 200ms 時点
            var (f0, _, _) = new PitchDetectorMpm(44100, 2048).Detect(span);
            var (f0Raw, _, _) = new PitchDetectorMpm(44100, 2048, octaveCorrection: false)
                .Detect(new ReadOnlySpan<float>(y, 8820, 2048));
            double cents = f0 > 0 ? 1200 * Math.Log2(f0 / freq) : 9999;
            Check(Math.Abs(cents) < 40,
                  $"{MusicNames.NoteName(midi)}({freq:F1}Hz)",
                  $"→ {f0:F1}Hz ({cents:+0;-0}c) / 補正なし {f0Raw:F1}Hz");
        }
    }

    static void TestChroma()
    {
        Console.WriteLine("ライブクロマ(Cメジャー和音):");
        int sr = 48000, n = 8192;
        var y = new float[n];
        foreach (var midi in new[] { 48, 52, 55 })  // C3 E3 G3
        {
            var s = Sine(MusicNames.MidiToHz(midi), sr, n, 0.3);
            for (int i = 0; i < n; i++) y[i] += s[i];
        }
        var chroma = LiveChroma.Compute(y, sr);
        Check(chroma != null, "クロマ計算");
        if (chroma != null)
        {
            double simC = LiveChroma.CosSim(chroma, LiveChroma.Template(0, "maj"));
            double simFs = LiveChroma.CosSim(chroma, LiveChroma.Template(6, "maj"));
            Check(simC > 0.8 && simC > simFs + 0.3,
                  "C:maj テンプレート一致", $"C={simC:F2} F#={simFs:F2}");
        }
    }

    static void TestSlidingMedian()
    {
        Console.WriteLine("スライディング中央値:");
        var rng = new Random(2);
        var src = Enumerable.Range(0, 500).Select(_ => rng.NextDouble()).ToArray();
        var dst = new double[500];
        SlidingMedian.Filter(src, dst, 17, new double[19]);
        bool ok = true;
        for (int i = 0; i < 500 && ok; i++)
        {
            var w = src.Skip(Math.Max(0, i - 8)).Take(Math.Min(500, i + 9) - Math.Max(0, i - 8))
                       .OrderBy(x => x).ToArray();
            double naive = w.Length % 2 == 1 ? w[w.Length / 2]
                                             : 0.5 * (w[w.Length / 2 - 1] + w[w.Length / 2]);
            if (Math.Abs(naive - dst[i]) > 1e-12) ok = false;
        }
        Check(ok, "naive 実装と一致(w=17, n=500)");
    }

    static void TestStftRoundtrip()
    {
        Console.WriteLine("STFT/ISTFT:");
        var y = Sine(220, 22050, 22050);
        var s = Stft.Compute(y, 22050, 2048, 512, 2048);
        var back = Stft.Inverse(s, y.Length);
        double err = 0;
        for (int i = 2048; i < y.Length - 2048; i++)
            err = Math.Max(err, Math.Abs(y[i] - back[i]));
        Check(err < 1e-3, "往復誤差(中央部)", $"max={err:E1}");
    }

    static void TestWsola()
    {
        Console.WriteLine("WSOLA 変速:");
        int sr = 44100;
        var y = Sine(440, sr, sr * 4);
        var src = new FloatArrayProvider(y, sr, 1);
        var w = new WsolaSampleProvider(src) { Rate = 0.5 };
        var outBuf = new float[sr * 10];
        int total = 0;
        while (total < outBuf.Length)
        {
            int n = w.Read(outBuf, total, Math.Min(4096, outBuf.Length - total));
            if (n == 0) break;
            total += n;
        }
        double lenRatio = (double)total / y.Length;
        Check(lenRatio > 1.85 && lenRatio < 2.15, "0.5倍速 → 長さ約2倍", $"×{lenRatio:F2}");

        var det = new PitchDetectorMpm(sr);
        var mid = new ReadOnlySpan<float>(outBuf, total / 2, 2048);
        var (f0, _, _) = det.Detect(mid);
        Check(Math.Abs(f0 - 440) < 5, "ピッチは 440Hz のまま", $"→ {f0:F1}Hz");
    }

    static void TestAnalysisConstraints()
    {
        Console.WriteLine("解析対象時間:");

        static bool IsAccepted(double seconds)
        {
            try
            {
                AnalysisConstraints.ValidateDuration(seconds);
                return true;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }

        Check(!IsAccepted(0.999), "1秒未満を拒否");
        Check(IsAccepted(1.0), "1秒を許可");
        Check(IsAccepted(AnalysisConstraints.MaxDurationSeconds), "20分を許可");
        Check(!IsAccepted(AnalysisConstraints.MaxDurationSeconds + 0.001), "20分超を拒否");
    }

    static void TestAmp()
    {
        Console.WriteLine("アンプシミュ(撥弦A2を通す):");
        var amp = new AmpSim();
        amp.Configure(44100);
        foreach (var p in (AmpPreset[])[AmpPreset.Clean, AmpPreset.Crunch,
                                        AmpPreset.Metal, AmpPreset.Lead])
        {
            amp.Preset = p;
            var y = DemoSong.RenderPluck(110, 0.5);
            amp.Process(y, y.Length);
            double peak = 0, rms = 0;
            bool sane = true;
            for (int i = 0; i < y.Length; i++)
            {
                if (!float.IsFinite(y[i])) sane = false;
                peak = Math.Max(peak, Math.Abs(y[i]));
                rms += (double)y[i] * y[i];
            }
            rms = Math.Sqrt(rms / y.Length);
            Check(sane && peak <= 1.0 && rms > 0.005,
                  p.ToString(), $"peak={peak:F2} rms={rms:F3}");
        }
    }

    static void TestGuide()
    {
        Console.WriteLine("練習ガイド生成(80BPM):");
        foreach (var def in PracticeExercises.All)
        {
            var (r, wav) = PracticeExercises.Generate(def, 80);
            bool ok = File.Exists(wav) && r.Duration > 5 && r.Beats.Length > 8 &&
                      (def.Kind == ExerciseKind.Chord
                          ? r.Chords.Count >= 8 && r.Notes.Count == 0
                          : r.Notes.Count >= 15 && r.Chords.Count == 0) &&
                      r.Notes.All(FretboardMapper.IsValid) &&
                      r.Notes.All(n => n.T + n.D < r.Duration) &&
                      r.Chords.All(c => c.End <= r.Duration);
            Check(ok, def.Title,
                  $"notes={r.Notes.Count} chords={r.Chords.Count} {r.Duration:F1}s");
        }
    }

    static void TestChordShapes()
    {
        Console.WriteLine("コードフォーム辞書:");
        bool tonesOk = true, fingeringOk = true;
        for (int pc = 0; pc < 12; pc++)
        {
            foreach (var q in new[] { "maj", "min" })
            {
                var frets = ChordShapes.ShapeFor(pc, q);
                var fingers = ChordShapes.FingersFor(pc, q);
                int third = (pc + (q == "min" ? 3 : 4)) % 12;
                var allowed = new HashSet<int> { pc, third, (pc + 7) % 12 };
                var pcs = new HashSet<int>();
                for (int s = 0; s < 6; s++)
                    if (frets[s] >= 0) pcs.Add((MusicNames.OpenStrings[s] + frets[s]) % 12);
                if (!pcs.IsSubsetOf(allowed) || !pcs.Contains(pc)) tonesOk = false;
                if (!ChordShapes.IsNaturalShape(frets, fingers)) fingeringOk = false;
            }
        }
        Check(tonesOk, "全24フォームが構成音のみ&ルート含む");
        Check(fingeringOk, "全24フォームが4フレット・4本指内の自然なまとまり");
        Check(!ChordShapes.IsNaturalShape([1, 7, -1, -1, -1, -1], [1, 4, 0, 0, 0, 0]),
              "離れすぎたフォームを拒否");
    }

    static void TestFretboardMapper()
    {
        Console.WriteLine("運指DP(ポジション):");

        static List<NoteEvent> Phrase(int[] midis, double start, double gap) =>
            midis.Select((m, i) => new NoteEvent { T = start + i * gap, D = gap * 0.8, Midi = m })
                 .ToList();
        static string Pos(IEnumerable<NoteEvent> ns) =>
            string.Join(",", ns.Select(n => n.Hand).Distinct());

        // 1) 8f ポジション(人差し指 8〜小指 11)に収まるフレーズ:
        //    G#3=5弦11 D#4=3弦8 D#5=1弦11 C5=1弦8 F4=3弦10。移動せずに弾けるはず
        var a = Phrase([56, 63, 75, 72, 75, 63, 72, 63, 65, 65, 63, 65, 63, 72], 0, 0.25);
        FretboardMapper.Assign(a);
        Check(a.All(FretboardMapper.IsValid), "弦・フレット・ポジションが整合");
        Check(a.Select(n => n.Hand).Distinct().Count() == 1,
              "1ポジションに収まるフレーズは移動しない", $"pos={Pos(a)}");
        Check(a.Where(n => n.Midi == 63).Select(n => (n.StringIndex, n.Fret)).Distinct().Count() == 1,
              "同じ音は同じ場所で弾く");
        Check(a.All(n => n.Finger is >= 1 and <= 4 && n.Finger == n.Fret - n.Hand + 1),
              "指番号 = フレット − 人差し指 + 1");

        // 2) 速いパッセージ(0.12s 間隔)の途中では動かず、3 秒の休符の後に 1 回だけ移動する
        var b = Phrase([69, 70, 71, 72, 69, 70, 71, 72], 0, 0.12);        // 5〜8f
        b.AddRange(Phrase([76, 77, 78, 79, 76, 77, 78, 79], 3.0, 0.12));   // 1弦 12〜15f のみ
        FretboardMapper.Assign(b);
        var segs = FretboardMapper.Segments(b);
        Check(segs.Count == 2 && segs[1].First == 8 && segs[1].Hand == 12,
              "ポジション移動は休符の後に1回だけ",
              string.Join(" ", segs.Select(s => $"{s.Hand}-{s.Pinky}f@{s.First}..{s.Last}")));

        // 3) 高いポジション(D#5=1弦11 を含む)の中の E4 は開放弦でなく 3弦9f で取る
        var c = Phrase([75, 63, 64, 65, 64, 63, 75], 0, 0.25);
        FretboardMapper.Assign(c);
        Check(c.All(n => n.Fret > 0) && c.Select(n => n.Hand).Distinct().Count() == 1,
              "高いポジションでは開放弦を混ぜない", $"pos={Pos(c)} frets=" +
              string.Join(",", c.Select(n => n.Fret)));

        // 4) 開放ポジションのフレーズ(E4 F4 G4 E4 D4 C4)は開放弦を使い、低い位置に留まる
        var d = Phrase([64, 65, 67, 64, 62, 60], 0, 0.25);
        FretboardMapper.Assign(d);
        Check(d.Any(n => n.Fret == 0) && d.All(n => n.Hand <= 2),
              "開放ポジションでは開放弦を使う", $"pos={Pos(d)}");

        // 5) hand を持たない旧キャッシュ JSON は読込時に運指が付く
        const string oldJson = """
            {"file":"old.wav","duration":1,"tempo":120,"beats":[],"bars":[],"tuning":[],
             "chords":[],"notes":[{"t":0,"d":0.2,"midi":72,"string":4,"fret":13,"name":"C5"},
                                  {"t":0.3,"d":0.2,"midi":76,"string":5,"fret":12,"name":"E5"}]}
            """;
        var loaded = AnalysisResult.FromJson(oldJson);
        Check(loaded.Notes.Count == 2 && loaded.Notes.All(FretboardMapper.IsValid),
              "hand 無しの旧 JSON を読むと運指が付く", $"pos={Pos(loaded.Notes)}");
        Check(AnalysisResult.FromJson(loaded.ToJson()).Notes
                  .Zip(loaded.Notes).All(p => p.First.Hand == p.Second.Hand &&
                                              p.First.Fret == p.Second.Fret),
              "hand を JSON に保存・復元");
    }

    static void TestDifficultyFilter()
    {
        Console.WriteLine("優しい譜面:");
        const double beat = 0.375; // 160 BPM: 優しいでは2拍に1音
        var original = new AnalysisResult
        {
            File = "difficulty-test.wav",
            Duration = 4.2,
            Tempo = 160,
            Beats = Enumerable.Range(0, 12).Select(i => i * beat).ToArray(),
            Bars = [0, 1.5, 3.0],
            Tuning = MusicNames.OpenStrings.Select(MusicNames.NoteName).ToArray(),
            Notes = Enumerable.Range(0, 11).Select(i => new NoteEvent
            {
                T = i * beat + 0.035,
                D = 0.22,
                Midi = 60 + i % 5,
                StringIndex = 0,
                Fret = 19,
                Name = "source",
            }).ToList(),
            Chords =
            [
                new() { Start = 0, End = 0.75, Label = "C", Root = 0, Quality = "maj", Frets = [19, 19, 19, 19, 19, 19] },
                new() { Start = 0.75, End = 1.5, Label = "G", Root = 7, Quality = "maj", Frets = [19, 19, 19, 19, 19, 19] },
                new() { Start = 1.5, End = 2.25, Label = "Am", Root = 9, Quality = "min", Frets = [19, 19, 19, 19, 19, 19] },
                new() { Start = 2.25, End = 4.2, Label = "F", Root = 5, Quality = "maj", Frets = [19, 19, 19, 19, 19, 19] },
            ],
        };

        var hard = DifficultyFilter.Apply(original, Difficulty.Hard);
        var easy = DifficultyFilter.Apply(original, Difficulty.Easy);

        Check(ReferenceEquals(hard, original), "難しいは原譜をそのまま使用");
        Check(easy.Notes.Count <= 6 && easy.Notes.Count < original.Notes.Count,
              "高速曲を2拍1音まで間引く", $"{original.Notes.Count}→{easy.Notes.Count}");
        Check(easy.Notes.All(n => easy.Beats.Any(b => Math.Abs(b - n.T) < 0.001)),
              "ノートを検出拍へ整列");
        Check(easy.Notes.All(FretboardMapper.IsValid), "簡略化後の運指(ポジション付き)を再配置");
        Check(easy.Chords.All(c => ChordShapes.IsNaturalShape(
                  c.Frets, ChordShapes.FingersFor(c.Root, c.Quality))),
              "コードを自然なフォームへ正規化");
        Check(original.Notes.All(n => n.Fret == 19 && n.Name == "source") &&
              original.Chords.All(c => c.Frets.All(f => f == 19)),
              "原譜データを変更しない");
    }
}

/// <summary>WASAPI/WinMM 入力の実機診断。どの構成なら IXO12 が開けるか総当たりする。</summary>
static class InputDiag
{
    public static int Run()
    {
        Console.WriteLine($"Root : {ProjectPaths.Root}");
        Console.WriteLine($"songs: {string.Join(", ", Directory.GetFiles(ProjectPaths.Songs).Select(Path.GetFileName))}");
        Console.WriteLine();

        using var en = new NAudio.CoreAudioApi.MMDeviceEnumerator();
        try
        {
            var def = en.GetDefaultAudioEndpoint(
                NAudio.CoreAudioApi.DataFlow.Capture, NAudio.CoreAudioApi.Role.Console);
            Console.WriteLine($"既定の入力: {def.FriendlyName}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"既定の入力: 取得失敗 0x{ex.HResult:X8}");
        }

        (bool Evs, int Buf, WaveFormat? Fmt)[] attempts =
        [
            (true, 20, null),
            (false, 50, null),
            (false, 100, WaveFormat.CreateIeeeFloatWaveFormat(48000, 2)),
            (false, 100, new WaveFormat(44100, 16, 2)),
        ];

        foreach (var dev in en.EnumerateAudioEndPoints(
            NAudio.CoreAudioApi.DataFlow.Capture, NAudio.CoreAudioApi.DeviceState.Active))
        {
            string mix;
            try { mix = dev.AudioClient.MixFormat.ToString(); }
            catch (Exception ex) { mix = $"MixFormat取得失敗 0x{ex.HResult:X8}"; }
            Console.WriteLine($"\n== {dev.FriendlyName}\n   {mix}");

            foreach (var (evs, buf, fmt) in attempts)
            {
                string label = $"evs={(evs ? 1 : 0)} buf={buf,3} fmt={fmt?.ToString() ?? "mix"}";
                NAudio.CoreAudioApi.WasapiCapture? cap = null;
                try
                {
                    cap = new NAudio.CoreAudioApi.WasapiCapture(dev, evs, buf);
                    if (fmt != null) cap.WaveFormat = fmt;
                    double peak = 0;
                    long bytes = 0;
                    cap.DataAvailable += (_, e) =>
                    {
                        bytes += e.BytesRecorded;
                        var wb = new WaveBuffer(e.Buffer);
                        if (cap.WaveFormat.Encoding == WaveFormatEncoding.IeeeFloat ||
                            cap.WaveFormat.BitsPerSample == 32)
                            for (int i = 0; i < e.BytesRecorded / 4; i++)
                                peak = Math.Max(peak, Math.Abs(wb.FloatBuffer[i]));
                        else
                            for (int i = 0; i < e.BytesRecorded / 2; i++)
                                peak = Math.Max(peak, Math.Abs(wb.ShortBuffer[i] / 32768.0));
                    };
                    cap.StartRecording();
                    Thread.Sleep(700);
                    cap.StopRecording();
                    Thread.Sleep(100);
                    Console.WriteLine($"   OK  {label} → 実際={cap.WaveFormat}, " +
                                      $"受信={bytes}B, ピーク={peak:F4}");
                    break;
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"   NG  {label}: 0x{ex.HResult:X8} " +
                                      $"{ex.Message.Split('\n')[0]}");
                }
                finally
                {
                    cap?.Dispose();
                }
            }
        }

        Console.WriteLine("\n== WinMM (WaveInEvent)");
        for (int i = 0; i < WaveInEvent.DeviceCount; i++)
        {
            var caps = WaveInEvent.GetCapabilities(i);
            try
            {
                using var wi = new WaveInEvent
                {
                    DeviceNumber = i,
                    WaveFormat = new WaveFormat(44100, 16, Math.Min(2, caps.Channels)),
                    BufferMilliseconds = 30,
                };
                double peak = 0;
                long bytes = 0;
                wi.DataAvailable += (_, e) =>
                {
                    bytes += e.BytesRecorded;
                    var wb = new WaveBuffer(e.Buffer);
                    for (int k = 0; k < e.BytesRecorded / 2; k++)
                        peak = Math.Max(peak, Math.Abs(wb.ShortBuffer[k] / 32768.0));
                };
                wi.StartRecording();
                Thread.Sleep(700);
                wi.StopRecording();
                Console.WriteLine($"   OK  [{i}] {caps.ProductName}: 受信={bytes}B, ピーク={peak:F4}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"   NG  [{i}] {caps.ProductName}: 0x{ex.HResult:X8} {ex.Message.Split('\n')[0]}");
            }
        }
        return 0;
    }
}

/// <summary>テスト用: float 配列をそのまま流す ISampleProvider。</summary>
sealed class FloatArrayProvider(float[] data, int sr, int ch) : ISampleProvider
{
    int _pos;
    public WaveFormat WaveFormat { get; } =
        WaveFormat.CreateIeeeFloatWaveFormat(sr, ch);

    public int Read(float[] buffer, int offset, int count)
    {
        int n = Math.Min(count, data.Length - _pos);
        if (n <= 0) return 0;
        Array.Copy(data, _pos, buffer, offset, n);
        _pos += n;
        return n;
    }
}
