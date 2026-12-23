using Entities.Localization;
using Microsoft.AspNetCore.Components;

namespace Wilco.Services;

/// <summary>Translated sentence with its words in bold ("**…**") rendered as is: <c>@Strong(T("Pour **{0} de plus** : {1}", …))</c>.</summary>
public static class RichMarkup
{
    public static MarkupString Strong(string text) => new(RichText.Html(text));
}
