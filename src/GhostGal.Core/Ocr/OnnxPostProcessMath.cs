using System.Text;
using GhostGal.Core.Geometry;

namespace GhostGal.Core.Ocr;

/// <summary>
/// Pure-C# PP-OCRv4/v5 DBNet connected-component horizontal line extraction and CTC greedy decoding
/// (zero OpenCV dependency).
/// </summary>
public static class OnnxPostProcessMath
{
    public static IReadOnlyList<PixelRect> ExtractHorizontalLineBoxes(
        ReadOnlySpan<float> probMap,
        int mapW,
        int mapH,
        float thresh = 0.3f,
        float unclipRatio = 1.5f)
    {
        if (mapW <= 0 || mapH <= 0 || probMap.Length < mapW * mapH)
        {
            return [];
        }

        bool[] visited = new bool[mapW * mapH];
        var queue = new Queue<int>(64);
        var boxes = new List<PixelRect>();

        for (int y = 0; y < mapH; y++)
        {
            for (int x = 0; x < mapW; x++)
            {
                int start = (y * mapW) + x;
                if (visited[start] || probMap[start] < thresh) continue;

                visited[start] = true;
                queue.Enqueue(start);
                int minX = x, maxX = x, minY = y, maxY = y;
                int area = 0;

                while (queue.Count > 0)
                {
                    int idx = queue.Dequeue();
                    int cx = idx % mapW;
                    int cy = idx / mapW;
                    area++;

                    if (cx < minX) minX = cx;
                    if (cx > maxX) maxX = cx;
                    if (cy < minY) minY = cy;
                    if (cy > maxY) maxY = cy;

                    TryEnqueue(probMap, visited, queue, mapW, mapH, thresh, cx - 1, cy);
                    TryEnqueue(probMap, visited, queue, mapW, mapH, thresh, cx + 1, cy);
                    TryEnqueue(probMap, visited, queue, mapW, mapH, thresh, cx, cy - 1);
                    TryEnqueue(probMap, visited, queue, mapW, mapH, thresh, cx, cy + 1);
                }

                int bw = (maxX - minX) + 1;
                int bh = (maxY - minY) + 1;
                if (area < 4 || bw < 2 || bh < 2) continue;

                double expand = Math.Max(0.0, unclipRatio - 1.0) * Math.Min(bw, bh) * 0.5;
                int pad = (int)Math.Round(expand);
                int left = Math.Max(0, minX - pad);
                int top = Math.Max(0, minY - pad);
                int right = Math.Min(mapW, maxX + 1 + pad);
                int bottom = Math.Min(mapH, maxY + 1 + pad);

                if (right > left && bottom > top)
                {
                    boxes.Add(new PixelRect(left, top, right, bottom));
                }
            }
        }

        // Sort horizontal ADV lines top-to-bottom, with left-to-right tie-break on overlapping rows.
        boxes.Sort((a, b) =>
        {
            int overlapY = Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top);
            int minH = Math.Max(1, Math.Min(a.Height, b.Height));
            if (overlapY > minH * 0.5)
            {
                return a.Left.CompareTo(b.Left);
            }
            return a.Top.CompareTo(b.Top);
        });

        return boxes;
    }

    private static void TryEnqueue(
        ReadOnlySpan<float> probMap,
        bool[] visited,
        Queue<int> queue,
        int mapW,
        int mapH,
        float thresh,
        int nx,
        int ny)
    {
        if ((uint)nx >= (uint)mapW || (uint)ny >= (uint)mapH) return;
        int nIdx = (ny * mapW) + nx;
        if (!visited[nIdx] && probMap[nIdx] >= thresh)
        {
            visited[nIdx] = true;
            queue.Enqueue(nIdx);
        }
    }

    public static string DecodeCtcGreedy(
        ReadOnlySpan<float> logits,
        int timeSteps,
        int numClasses,
        IReadOnlyList<string> dictionary)
    {
        if (timeSteps <= 0 || numClasses <= 1 || logits.Length < timeSteps * numClasses)
        {
            return string.Empty;
        }

        var sb = new StringBuilder(timeSteps);
        int prevIndex = -1;

        for (int t = 0; t < timeSteps; t++)
        {
            int rowOffset = t * numClasses;
            int bestIdx = 0;
            float bestVal = logits[rowOffset];

            for (int c = 1; c < numClasses; c++)
            {
                float v = logits[rowOffset + c];
                if (v > bestVal)
                {
                    bestVal = v;
                    bestIdx = c;
                }
            }

            if (bestIdx != 0 && bestIdx != prevIndex && bestIdx < dictionary.Count)
            {
                sb.Append(dictionary[bestIdx]);
            }

            prevIndex = bestIdx;
        }

        return sb.ToString();
    }
}
