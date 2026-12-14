using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using VsAgentic.Services.Dictation;
using Xunit;

namespace VsAgentic.Services.Tests;

/// <summary>
/// The recorder against the real default microphone. Stop runs on the UI
/// thread in Visual Studio, so it must come back quickly every time.
/// </summary>
public class WaveRecorderTests
{
    [MicrophoneFact]
    public void A_recording_holds_the_time_it_ran_and_stops_quickly()
    {
        using var recorder = new WaveRecorder();
        recorder.Start();
        Thread.Sleep(1200);

        var watch = Stopwatch.StartNew();
        var wav = recorder.Stop();
        watch.Stop();

        Assert.True(watch.ElapsedMilliseconds < 1000, $"Stop took {watch.ElapsedMilliseconds} ms");
        // 16 kHz, 16-bit mono: 32000 bytes a second, plus the 44-byte header.
        // Buffers are 200 ms, and Stop also takes the partly filled one.
        var seconds = (wav.Length - 44) / 32000.0;
        Assert.InRange(seconds, 0.9, 1.6);
        Assert.False(recorder.IsRecording);
    }

    [MicrophoneFact]
    public async Task Starting_and_stopping_at_once_many_times_does_not_hang()
    {
        var run = Task.Run(() =>
        {
            using var recorder = new WaveRecorder();
            for (var i = 0; i < 40; i++)
            {
                recorder.Start();
                Thread.Sleep(i % 5 * 60);   // 0 to 240 ms: inside and across buffer boundaries
                recorder.Stop();
            }
        });

        var finished = await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(30)));
        Assert.Same(run, finished);
        await run;
    }

    [MicrophoneFact]
    public void Stop_without_start_and_twice_is_harmless()
    {
        using var recorder = new WaveRecorder();
        Assert.Empty(recorder.Stop());

        recorder.Start();
        Thread.Sleep(300);
        Assert.NotEmpty(recorder.Stop());
        Assert.Empty(recorder.Stop());
    }
}

/// <summary>Skipped, and shown as skipped, when Windows has no recording device.</summary>
public sealed class MicrophoneFactAttribute : FactAttribute
{
    public MicrophoneFactAttribute()
    {
        if (waveInGetNumDevs() == 0)
            Skip = "No microphone is connected.";
    }

    [DllImport("winmm.dll")] private static extern uint waveInGetNumDevs();
}
