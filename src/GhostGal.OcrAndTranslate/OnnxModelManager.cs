using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GhostGal.Core.Diagnostics;

namespace GhostGal.OcrAndTranslate;

public enum OnnxModelInstallState
{
    Missing = 0,
    Installed = 1,
    Corrupt = 2,
}

public sealed record OnnxModelExpectedHashes(
    string DetSha256,
    string RecSha256,
    string DictSha256);

public sealed record OnnxModelStatus(
    OnnxModelInstallState State,
    string ModelsRootDir,
    string ModelVariant,
    bool Sha256Verified,
    string Summary);

public sealed record OnnxImportResult(bool Succeeded, string Message);

/// <summary>
/// Manages local RapidOCR PP-OCRv5/v4 ONNX models with ModelScope-primary + GitHub-fallback download,
/// offline folder import, and mandatory SHA-256 verification before activation.
/// </summary>
public sealed class OnnxModelManager
{
    public const string DetModelFileName = "det.onnx";
    public const string RecModelFileName = "rec.onnx";
    public const string DictFileName = "dict.txt";
    private const string ManifestFileName = "manifest.json";

    // RapidOCR pre-converted PP-OCRv5 unified CJK models: ModelScope primary mirror + GitHub release fallback.
    private static readonly (string TargetFile, string PrimaryUrl, string FallbackUrl)[] MirrorArtifacts =
    [
        (
            DetModelFileName,
            "https://www.modelscope.cn/models/RapidAI/RapidOCR/resolve/master/onnx/PP-OCRv5/det/ch_PP-OCRv5_mobile_det.onnx",
            "https://github.com/RapidAI/RapidOCR/releases/download/v3.0.0/ch_PP-OCRv5_mobile_det.onnx"
        ),
        (
            RecModelFileName,
            "https://www.modelscope.cn/models/RapidAI/RapidOCR/resolve/master/onnx/PP-OCRv5/rec/ch_PP-OCRv5_rec_mobile_infer.onnx",
            "https://github.com/RapidAI/RapidOCR/releases/download/v3.0.0/ch_PP-OCRv5_rec_mobile_infer.onnx"
        ),
        (
            DictFileName,
            "https://www.modelscope.cn/models/RapidAI/RapidOCR/resolve/master/paddle/PP-OCRv5/rec/ch_PP-OCRv5_rec_mobile_infer/ppocrv5_dict.txt",
            "https://raw.githubusercontent.com/PaddlePaddle/PaddleOCR/main/ppocr/utils/dict/ppocrv5_dict.txt"
        ),
    ];

    private sealed record InstalledManifest(
        int SchemaVersion,
        string ModelVariant,
        string DetSha256,
        string RecSha256,
        string DictSha256,
        bool Sha256Verified,
        DateTimeOffset InstalledAtUtc);

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly string _modelsRootDir;

    public string ModelsRootDir => _modelsRootDir;
    public string DetModelPath => Path.Combine(_modelsRootDir, DetModelFileName);
    public string RecModelPath => Path.Combine(_modelsRootDir, RecModelFileName);
    public string DictPath => Path.Combine(_modelsRootDir, DictFileName);

    public OnnxModelManager(string? modelsRootDir = null)
    {
        _modelsRootDir = string.IsNullOrWhiteSpace(modelsRootDir)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GhostGal", "models", "ppocr")
            : modelsRootDir;
    }

    public OnnxModelStatus GetStatus()
    {
        bool hasDet = File.Exists(DetModelPath);
        bool hasRec = File.Exists(RecModelPath);
        bool hasDict = File.Exists(DictPath);

        if (!hasDet && !hasRec && !hasDict)
        {
            return new OnnxModelStatus(OnnxModelInstallState.Missing, _modelsRootDir, "PP-OCRv5", false, "未安装 ONNX PP-OCR 模型（可离线导入或镜像下载）。");
        }

        if (!hasDet || !hasRec || !hasDict)
        {
            return new OnnxModelStatus(OnnxModelInstallState.Corrupt, _modelsRootDir, "PP-OCRv5", false, "ONNX 模型文件不完整（缺少 det.onnx / rec.onnx / dict.txt）。");
        }

        string manifestPath = Path.Combine(_modelsRootDir, ManifestFileName);
        if (File.Exists(manifestPath))
        {
            try
            {
                var manifest = JsonSerializer.Deserialize<InstalledManifest>(File.ReadAllText(manifestPath, Encoding.UTF8), JsonOptions);
                if (manifest is not null)
                {
                    bool hashesMatch =
                        string.Equals(ComputeFileSha256(DetModelPath), manifest.DetSha256, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(ComputeFileSha256(RecModelPath), manifest.RecSha256, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(ComputeFileSha256(DictPath), manifest.DictSha256, StringComparison.OrdinalIgnoreCase);

                    if (!hashesMatch)
                    {
                        return new OnnxModelStatus(OnnxModelInstallState.Corrupt, _modelsRootDir, manifest.ModelVariant, false, "ONNX 模型 SHA-256 校验失败，文件可能已损坏，请重新导入或下载。");
                    }

                    string statusText = manifest.Sha256Verified
                        ? $"已安装 {manifest.ModelVariant}（已通过预期 SHA-256 校验，按需懒加载）。"
                        : $"已安装 {manifest.ModelVariant}（仅记录本地哈希，未对照官方预期哈希校验，按需懒加载）。";
                    return new OnnxModelStatus(OnnxModelInstallState.Installed, _modelsRootDir, manifest.ModelVariant, manifest.Sha256Verified, statusText);
                }
            }
            catch
            {
                return new OnnxModelStatus(OnnxModelInstallState.Corrupt, _modelsRootDir, "PP-OCRv5", false, "ONNX 模型清单损坏，请重新导入。");
            }
        }

        return new OnnxModelStatus(OnnxModelInstallState.Installed, _modelsRootDir, "PP-OCR-Offline", false, "检测到本地 ONNX 模型文件（未附带清单哈希）。");
    }

    public OnnxImportResult ImportOfflineDirectory(
        string sourceDir,
        OnnxModelExpectedHashes? expectedHashes = null,
        string modelVariant = "PP-OCRv5")
    {
        if (string.IsNullOrWhiteSpace(sourceDir) || !Directory.Exists(sourceDir))
        {
            return new OnnxImportResult(false, "指定的离线模型目录不存在。");
        }

        string? srcDet = FindArtifact(sourceDir, DetModelFileName, "*det*.onnx");
        string? srcRec = FindArtifact(sourceDir, RecModelFileName, "*rec*.onnx");
        string? srcDict = FindArtifact(sourceDir, DictFileName, "*dict*.txt", "*keys*.txt");

        if (srcDet is null || srcRec is null || srcDict is null)
        {
            return new OnnxImportResult(false, "目录缺少必要文件：需包含检测模型 (*det*.onnx)、识别模型 (*rec*.onnx) 与字典 (*dict*.txt / *keys*.txt)。");
        }

        string detTmp = DetModelPath + ".tmp";
        string recTmp = RecModelPath + ".tmp";
        string dictTmp = DictPath + ".tmp";
        string manifestTmp = Path.Combine(_modelsRootDir, ManifestFileName + ".tmp");

        try
        {
            Directory.CreateDirectory(_modelsRootDir);

            // Stage all 3 files to .tmp first, compute & verify SHA-256 from staged bytes before swapping into place.
            File.Copy(srcDet, detTmp, overwrite: true);
            File.Copy(srcRec, recTmp, overwrite: true);
            File.Copy(srcDict, dictTmp, overwrite: true);

            string detSha = ComputeFileSha256(detTmp);
            string recSha = ComputeFileSha256(recTmp);
            string dictSha = ComputeFileSha256(dictTmp);

            if (expectedHashes is not null)
            {
                bool detOk = string.Equals(detSha, expectedHashes.DetSha256, StringComparison.OrdinalIgnoreCase);
                bool recOk = string.Equals(recSha, expectedHashes.RecSha256, StringComparison.OrdinalIgnoreCase);
                bool dictOk = string.Equals(dictSha, expectedHashes.DictSha256, StringComparison.OrdinalIgnoreCase);
                if (!detOk || !recOk || !dictOk)
                {
                    CleanupTempFiles(detTmp, recTmp, dictTmp, manifestTmp);
                    return new OnnxImportResult(false, "离线模型 SHA-256 校验不匹配，已拒绝导入以防止模型损坏或篡改。");
                }
            }

            bool verifiedAgainstExpected = expectedHashes is not null;
            var manifest = new InstalledManifest(
                SchemaVersion: 1,
                ModelVariant: modelVariant,
                DetSha256: detSha,
                RecSha256: recSha,
                DictSha256: dictSha,
                Sha256Verified: verifiedAgainstExpected,
                InstalledAtUtc: DateTimeOffset.UtcNow);

            File.WriteAllText(manifestTmp, JsonSerializer.Serialize(manifest, JsonOptions), Encoding.UTF8);

            // Commit staged triplet + manifest after all bytes and hashes succeeded.
            File.Move(detTmp, DetModelPath, overwrite: true);
            File.Move(recTmp, RecModelPath, overwrite: true);
            File.Move(dictTmp, DictPath, overwrite: true);
            File.Move(manifestTmp, Path.Combine(_modelsRootDir, ManifestFileName), overwrite: true);

            string msg = verifiedAgainstExpected
                ? $"离线模型导入成功（{modelVariant}，已通过预期 SHA-256 校验）。"
                : $"离线模型导入成功（{modelVariant}，已记录本地哈希；未提供官方预期哈希对照）。";
            return new OnnxImportResult(true, msg);
        }
        catch (Exception ex)
        {
            CleanupTempFiles(detTmp, recTmp, dictTmp, manifestTmp);
            return new OnnxImportResult(false, PathSanitizer.SanitizeText($"离线模型导入失败: {ex.Message}"));
        }
    }

    public async Task<OnnxImportResult> DownloadFromMirrorsAsync(
        IProgress<double>? progress = null,
        CancellationToken ct = default,
        HttpClient? httpClient = null)
    {
        string stagingDir = Path.Combine(Path.GetTempPath(), "GhostGal_OnnxDl_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stagingDir);
        bool ownsClient = httpClient is null;
        HttpClient client = httpClient ?? new HttpClient { Timeout = TimeSpan.FromMinutes(3) };

        try
        {
            for (int i = 0; i < MirrorArtifacts.Length; i++)
            {
                var (targetFile, primaryUrl, fallbackUrl) = MirrorArtifacts[i];
                string destPath = Path.Combine(stagingDir, targetFile);
                bool downloaded = await TryDownloadFileAsync(client, primaryUrl, destPath, ct).ConfigureAwait(false)
                                  || await TryDownloadFileAsync(client, fallbackUrl, destPath, ct).ConfigureAwait(false);

                if (!downloaded)
                {
                    return new OnnxImportResult(false, $"下载 {targetFile} 失败（ModelScope 主镜像与 GitHub 备用镜像均不可达），可使用离线目录导入。");
                }
                progress?.Report((i + 1) / (double)MirrorArtifacts.Length);
            }

            return ImportOfflineDirectory(stagingDir, expectedHashes: null, modelVariant: "PP-OCRv5-Mobile");
        }
        catch (OperationCanceledException)
        {
            return new OnnxImportResult(false, "模型下载已取消。");
        }
        catch (Exception ex)
        {
            return new OnnxImportResult(false, PathSanitizer.SanitizeText($"模型下载异常: {ex.Message}"));
        }
        finally
        {
            if (ownsClient) client.Dispose();
            try { Directory.Delete(stagingDir, recursive: true); } catch { }
        }
    }

    private static async Task<bool> TryDownloadFileAsync(HttpClient client, string url, string destPath, CancellationToken ct)
    {
        try
        {
            using var resp = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return false;
            string? mediaType = resp.Content.Headers.ContentType?.MediaType;
            if (!string.IsNullOrWhiteSpace(mediaType) &&
                mediaType.Contains("html", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            await using var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using var dst = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None);
            await src.CopyToAsync(dst, ct).ConfigureAwait(false);
            await dst.FlushAsync(ct).ConfigureAwait(false);
            return new FileInfo(destPath).Length > 0;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return false;
        }
    }

    private static string? FindArtifact(string dir, string exactName, params string[] patterns)
    {
        string exact = Path.Combine(dir, exactName);
        if (File.Exists(exact)) return exact;
        foreach (string pattern in patterns)
        {
            string? match = Directory.GetFiles(dir, pattern, SearchOption.TopDirectoryOnly).FirstOrDefault();
            if (match is not null) return match;
        }
        return null;
    }

    private static void CleanupTempFiles(params string[] paths)
    {
        foreach (string p in paths)
        {
            try
            {
                if (File.Exists(p)) File.Delete(p);
            }
            catch { }
        }
    }

    public static string ComputeFileSha256(string filePath)
    {
        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        byte[] hash = SHA256.HashData(fs);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
