using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Services;

/// <summary>
///     Language of each person: their choice in My account, otherwise the default language of the Settings. Used by the interface and by
///     emails and notifications, sent in each recipient's language.
/// </summary>
public interface ILanguageService
{
    /// <summary>The person's language: their choice, the default language and the one retained.</summary>
    Task<MyLanguageDto> GetAsync(AppUser user, CancellationToken ct);

    /// <summary>Saves the person's choice; null or empty: back to the default language.</summary>
    Task<MyLanguageDto> SetAsync(AppUser user, string? language, CancellationToken ct);

    /// <summary>Language retained for each address (lowercased): the one chosen by the person, otherwise the default language.</summary>
    Task<IReadOnlyDictionary<string, string>> ForRecipientsAsync(IEnumerable<string> emails, CancellationToken ct);

    /// <summary>Default language of Settings › Interface: shared channels (Teams, ticket, webhooks), recipient without an account.</summary>
    string DefaultLanguage { get; }
}

internal sealed class LanguageService(IUserLanguageStore store, ISettingsService settings) : ILanguageService
{
    public async Task<MyLanguageDto> GetAsync(AppUser user, CancellationToken ct) =>
        Describe(Languages.Normalize(await store.GetAsync(user.Id, ct)));

    public async Task<MyLanguageDto> SetAsync(AppUser user, string? language, CancellationToken ct)
    {
        var chosen = string.IsNullOrWhiteSpace(language)
            ? null
            : Languages.Normalize(language) ?? throw ApiException.Validation(Messages.Account_Language_Unknown);
        await store.SetAsync(user.Id, user.MailAddress, chosen, ct);
        return Describe(chosen);
    }

    public async Task<IReadOnlyDictionary<string, string>> ForRecipientsAsync(IEnumerable<string> emails, CancellationToken ct)
    {
        var addresses = emails.Select(UserLanguageStore.NormalizeEmail).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        var chosen = await store.ByEmailAsync(addresses, ct);
        return addresses.ToDictionary(a => a, a => Languages.Effective(chosen.GetValueOrDefault(a), Default), StringComparer.Ordinal);
    }

    public string DefaultLanguage => Default;

    private string Default => Languages.Effective(null, settings.GetText(InterfaceSettings.Language));

    private MyLanguageDto Describe(string? chosen) => new() { Chosen = chosen, Default = Default, Effective = Languages.Effective(chosen, Default) };
}
