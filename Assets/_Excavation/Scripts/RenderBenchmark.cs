using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using TMPro;
using UnityEngine;

// Runs every combination of quality level, view (opaque / x-ray) and condition (distance, volume edge length), records CPU/GPU frame times
// via FrameTimingManager, shows progress and results in front of the headset and writes a CSV
// to Application.persistentDataPath. The volume is kept in front of the camera and spins,
// so the result barely depends on where the user looks. Distance 0 = volume hidden (baseline).
public class RenderBenchmark : MonoBehaviour
{
    public Transform volume;
    [Tooltip("Optional; also measures the x-ray transfer function, where rays rarely terminate early")]
    public VolumeLoader loader;
    public string[] qualityLevels = { "High Fidelity", "Performant" };
    // x = distance to the camera in m (0 = volume hidden), y = volume edge length in m
    public Vector2[] conditions = { new(0f, 0.4f), new(2f, 0.4f), new(0.6f, 0.4f), new(0.9f, 1f) };
    public float startDelay = 3f;
    public float warmup = 1f;
    public float duration = 4f;
    public float spinDegreesPerSecond = 45f;

    float currentDistance;
    TextMeshPro hud;
    readonly FrameTiming[] timing = new FrameTiming[1];

    IEnumerator Start()
    {
        hud = new GameObject("BenchmarkHud").AddComponent<TextMeshPro>();
        hud.rectTransform.sizeDelta = new Vector2(0.7f, 0.3f);
        hud.enableAutoSizing = true;
        hud.fontSizeMin = 0.05f;
        hud.fontSizeMax = 0.3f;
        hud.alignment = TextAlignmentOptions.Center;

        var originalQuality = QualitySettings.GetQualityLevel();
        var originalPosition = volume.position;
        var originalScale = volume.localScale;
        var csv = new StringBuilder("quality,view,distance_m,size_m,frames,frame_ms_median,frame_ms_p95,cpu_ms_median,cpu_ms_p95,gpu_ms_median,gpu_ms_p95\n");
        var summary = new StringBuilder();
        var views = loader != null ? new[] { false, true } : new[] { false };
        int run = 0, runs = qualityLevels.Length * views.Length * conditions.Length;

        for (float t = startDelay; t > 0f; t -= Time.unscaledDeltaTime)
        {
            hud.text = $"Benchmark starts in {t:F0} s\nlook straight ahead";
            yield return null;
        }

        // Conditions give the longest edge in m, whatever the physical size of the dataset
        float longestEdge = 1f;
        if (loader != null)
        {
            var s = loader.Volume.dataset.scale;
            longestEdge = Mathf.Max(s.x, s.y, s.z);
        }

        foreach (var quality in qualityLevels)
        {
            int index = Array.IndexOf(QualitySettings.names, quality);
            if (index < 0) { Debug.LogWarning($"Quality level '{quality}' not found"); run += views.Length * conditions.Length; continue; }
            QualitySettings.SetQualityLevel(index, true);

            foreach (bool xray in views)
            foreach (var condition in conditions)
            {
                if (loader != null) loader.SetXray(xray);
                string view = xray ? "xray" : "opaque";
                float distance = condition.x;
                string conditionName = distance > 0f ? $"{condition.y} m @ {distance} m" : "no volume";
                run++;
                currentDistance = distance;
                volume.localScale = Vector3.one * (condition.y / longestEdge);
                volume.gameObject.SetActive(distance > 0f);
                string label = $"{run}/{runs}  {quality}  {view}  {conditionName}";
                yield return new WaitForSecondsRealtime(warmup);

                var frame = new List<double>();
                var cpu = new List<double>();
                var gpu = new List<double>();
                for (float t = 0f; t < duration; t += Time.unscaledDeltaTime)
                {
                    yield return null;
                    FrameTimingManager.CaptureFrameTimings();
                    if (FrameTimingManager.GetLatestTimings(1, timing) > 0)
                    {
                        cpu.Add(timing[0].cpuFrameTime);
                        gpu.Add(timing[0].gpuFrameTime);
                    }
                    frame.Add(Time.unscaledDeltaTime * 1000.0);
                    hud.text = $"{label}\n{1000.0 / Pct(frame, 0.5):F0} fps   CPU {Pct(cpu, 0.5):F1} ms   GPU {Pct(gpu, 0.5):F1} ms";
                }

                csv.AppendLine(FormattableString.Invariant(
                    $"{quality},{view},{distance},{condition.y},{frame.Count},{Pct(frame, 0.5):F2},{Pct(frame, 0.95):F2},{Pct(cpu, 0.5):F2},{Pct(cpu, 0.95):F2},{Pct(gpu, 0.5):F2},{Pct(gpu, 0.95):F2}"));
                summary.AppendLine($"{quality,-13} {view,-6} {conditionName,-14} {1000.0 / Pct(frame, 0.5),3:F0} fps  GPU {Pct(gpu, 0.5),4:F1} ms");
            }
        }

        currentDistance = 0f;
        volume.position = originalPosition;
        volume.localScale = originalScale;
        volume.gameObject.SetActive(true);
        if (loader != null) loader.SetXray(false);
        QualitySettings.SetQualityLevel(originalQuality, true);

        string path = Path.Combine(Application.persistentDataPath, $"benchmark_{DateTime.Now:yyyyMMdd_HHmmss}.csv");
        File.WriteAllText(path, csv.ToString());
        Debug.Log($"Benchmark done: {path}\n{csv}");
        hud.text = $"<b>Benchmark done</b> (target 90 fps = 11.1 ms)\n<mspace=0.55em>{summary}</mspace>";
    }

    void LateUpdate()
    {
        var cam = Camera.main;
        if (cam == null || hud == null) return;
        var head = cam.transform;

        hud.transform.SetPositionAndRotation(head.position + head.forward * 0.8f - head.up * 0.35f, head.rotation);

        if (currentDistance > 0f)
        {
            volume.position = head.position + head.forward * currentDistance;
            volume.Rotate(Vector3.up, spinDegreesPerSecond * Time.unscaledDeltaTime, Space.World);
        }
    }

    static double Pct(List<double> values, double p)
    {
        if (values.Count == 0) return 0;
        var sorted = values.OrderBy(v => v).ToList();
        return sorted[(int)Math.Min(sorted.Count - 1, Math.Floor(p * sorted.Count))];
    }
}
