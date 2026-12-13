using System.IO;
using System.Net;
using System.Net.Sockets;
using CricZTV.App.Services;
using LibVLCSharp.Shared;

namespace CricZTV.Tests;

public class PlayerEngineAndCompatibilityTests
{
    [Fact]
    public async Task LibVlc_InitializesAndHandlesInvalidStreamWithoutCrash()
    {
        using var engine = new PlayerEngineService();
        var libVlc = engine.EnsureLibVlc();
        Assert.NotNull(libVlc);

        using var player = new MediaPlayer(libVlc);
        var errorTriggered = new TaskCompletionSource<bool>();
        player.EncounteredError += (_, _) => errorTriggered.TrySetResult(true);

        using var badMedia = engine.CreateMedia("http://127.0.0.1:59996/invalid_stream.m3u8", forceLowQuality: false);
        player.Play(badMedia);

        var completed = await Task.WhenAny(errorTriggered.Task, Task.Delay(5000));
        player.Stop();

        Assert.Equal(errorTriggered.Task, completed);
        Assert.True(await errorTriggered.Task);
    }

    [Fact]
    public async Task LibVlc_PlaysValidLoopbackMediaStream()
    {
        using var server = new HttpListener();
        var port = GetFreePort();
        server.Prefixes.Add($"http://127.0.0.1:{port}/");
        server.Start();

        var wavBytes = CreateSilentWav(durationMs: 600);
        var serveTask = Task.Run(async () =>
        {
            var ctx = await server.GetContextAsync();
            ctx.Response.ContentType = "audio/wav";
            ctx.Response.ContentLength64 = wavBytes.Length;
            await ctx.Response.OutputStream.WriteAsync(wavBytes);
            ctx.Response.Close();
        });

        using var engine = new PlayerEngineService();
        var libVlc = engine.EnsureLibVlc();
        using var player = new MediaPlayer(libVlc);
        player.Mute = true;

        var playingTcs = new TaskCompletionSource<bool>();
        player.Playing += (_, _) => playingTcs.TrySetResult(true);

        using var media = engine.CreateMedia($"http://127.0.0.1:{port}/test.wav|user-agent=CricZTest/1.0", forceLowQuality: true);
        player.Play(media);

        var winner = await Task.WhenAny(playingTcs.Task, Task.Delay(6000));
        player.Stop();
        await serveTask.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.Equal(playingTcs.Task, winner);
        Assert.True(await playingTcs.Task);
    }

    private static byte[] CreateSilentWav(int durationMs)
    {
        const int sampleRate = 8000;
        const short channels = 1;
        const short bitsPerSample = 16;
        var numSamples = sampleRate * durationMs / 1000;
        var dataSize = numSamples * channels * (bitsPerSample / 8);

        using var ms = new MemoryStream(44 + dataSize);
        using var bw = new BinaryWriter(ms);
        bw.Write("RIFF"u8);
        bw.Write(36 + dataSize);
        bw.Write("WAVE"u8);
        bw.Write("fmt "u8);
        bw.Write(16);
        bw.Write((short)1);
        bw.Write(channels);
        bw.Write(sampleRate);
        bw.Write(sampleRate * channels * (bitsPerSample / 8));
        bw.Write((short)(channels * (bitsPerSample / 8)));
        bw.Write(bitsPerSample);
        bw.Write("data"u8);
        bw.Write(dataSize);
        bw.Write(new byte[dataSize]);
        return ms.ToArray();
    }

    private static int GetFreePort()
    {
        using var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        return ((IPEndPoint)l.LocalEndpoint).Port;
    }
}
