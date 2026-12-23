using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using UnityEngine;

// Writes one JSON Lines file per session to persistentDataPath/sessions. The file is created with the first event.
// Lines keep the order of the events: a stroke still waiting for its counts holds back the ones after it.
public sealed class ExcavationLog : IDisposable
{
    readonly Queue<ExcavationEvent> queue = new();
    readonly SessionEvent session;
    readonly Stopwatch clock = Stopwatch.StartNew(); // Unity's clock resets when play mode ends
    StreamWriter writer;
    bool failed;

    public string FilePath { get; private set; }
    public float Now => (float)clock.Elapsed.TotalSeconds;

    public ExcavationLog(SessionEvent session)
    {
        this.session = session;
        session.type = "session";
        session.startedUtc = DateTime.UtcNow.ToString("o");
    }

    public void Add(ExcavationEvent e)
    {
        queue.Enqueue(e);
        Flush();
    }

    public void Flush()
    {
        while (queue.Count > 0 && queue.Peek().Complete)
            Write(queue.Dequeue());
    }

    void Write(ExcavationEvent e)
    {
        if (failed)
            return;
        try
        {
            if (writer == null)
            {
                string dir = Path.Combine(Application.persistentDataPath, "sessions");
                Directory.CreateDirectory(dir);
                FilePath = Path.Combine(dir, $"session_{DateTime.Now:yyyyMMdd_HHmmss_fff}.jsonl");
                writer = new StreamWriter(FilePath) { AutoFlush = true }; // survives a crash
                writer.WriteLine(JsonUtility.ToJson(session));
            }
            writer.WriteLine(JsonUtility.ToJson(e));
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            failed = true; // keep digging without a log
            UnityEngine.Debug.LogError($"Session log stopped: {ex.Message}");
        }
    }

    public void Dispose()
    {
        while (queue.Count > 0)
        {
            var e = queue.Dequeue();
            if (!e.Complete && e is StrokeEvent stroke)
                stroke.countsValid = false;
            Write(e);
        }
        writer?.Dispose();
    }
}
