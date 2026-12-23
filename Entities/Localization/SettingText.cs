using Entities.Models;

namespace Entities.Localization;

/// <summary>
///     A setting in the person's language: label, description, unit and choices go through <see cref="Text.T(string)" />;
///     key, group and values stay as is (identifiers). Translation: <c>Entities/Resources/Ui/en/parametres.json</c>.
/// </summary>
public static class SettingText
{
    public static SettingDto Translate(SettingDto setting)
    {
        ArgumentNullException.ThrowIfNull(setting);
        return setting with
        {
            Label = Text.T(setting.Label),
            Description = Text.T(setting.Description),
            Unit = setting.Unit is null ? null : Text.T(setting.Unit),
            Choices = [.. setting.Choices.Select(c => c with { Label = Text.T(c.Label) })]
        };
    }
}
