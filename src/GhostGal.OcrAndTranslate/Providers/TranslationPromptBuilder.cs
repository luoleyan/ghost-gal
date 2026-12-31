using System.Text;
using GhostGal.Core.Profiles;
using GhostGal.Core.Translation;

namespace GhostGal.OcrAndTranslate.Providers;

/// <summary>
/// Builds concise Galgame ADV system prompts with optional user-customized prompt template
/// and canonical per-game terminology glossary injection.
/// </summary>
public static class TranslationPromptBuilder
{
    public static string BuildSystemPrompt(
        TranslationProviderConfig config,
        IReadOnlyDictionary<string, string>? glossary)
    {
        var cfg = config.Normalize();
        var sb = new StringBuilder(384);
        if (!string.IsNullOrWhiteSpace(cfg.CustomSystemPrompt))
        {
            sb.Append(cfg.CustomSystemPrompt);
        }
        else
        {
            sb.Append($"You are a concise Galgame visual novel translator ({cfg.PromptVersion}). ")
              .Append($"Translate the latest dialogue line naturally from {cfg.SourceLang} to {cfg.TargetLang}. ")
              .Append("Output ONLY the translated dialogue text with no explanations or quotes.");
        }

        if (glossary is not null && glossary.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Use these fixed character names and terminology mappings exactly:");
            foreach (var kvp in glossary.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                string? k = GameProfile.SanitizeSingleLine(kvp.Key, maxLength: 64);
                string? v = GameProfile.SanitizeSingleLine(kvp.Value, maxLength: 64);
                if (k is not null && v is not null)
                {
                    sb.Append(k).Append(" => ").AppendLine(v);
                }
            }
        }

        return sb.ToString().Trim();
    }
}
