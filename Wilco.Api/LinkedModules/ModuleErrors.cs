using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Exceptions;

namespace Wilco.Api.LinkedModules;

/// <summary>Refusals of the core about a module, as the API gives them.</summary>
internal static class ModuleErrors
{
    /// <summary>The refusals of <paramref name="work" />, as errors of the API.</summary>
    public static async Task<T> OfAsync<T>(Func<Task<T>> work)
    {
        try
        {
            return await work();
        }
        catch (ModuleRefusedException refused)
        {
            throw Of(refused);
        }
    }

    public static ApiException Of(ModuleRefusedException refused)
    {
        var (status, message) = refused.Code switch
        {
            ModuleErrorCodes.Unknown => (StatusCodes.Status404NotFound, Messages.Error_Module_Unknown),
            ModuleErrorCodes.UnknownPlace => (StatusCodes.Status404NotFound, Messages.Error_Module_UnknownPlace),
            ModuleErrorCodes.UnknownFunction => (StatusCodes.Status404NotFound, Messages.Error_Module_UnknownFunction),
            ModuleErrorCodes.BadName => (StatusCodes.Status400BadRequest, Messages.Error_Module_BadName),
            ModuleErrorCodes.BadIdentifier => (StatusCodes.Status400BadRequest, Messages.Error_Module_BadIdentifier),
            ModuleErrorCodes.BadDeclaration => (StatusCodes.Status400BadRequest, Messages.Error_Module_BadDeclaration),
            ModuleErrorCodes.BadArgument => (StatusCodes.Status400BadRequest, Messages.Error_Module_BadArgument),
            ModuleErrorCodes.KindLowered => (StatusCodes.Status400BadRequest, Messages.Error_Module_KindLowered),
            ModuleErrorCodes.NeedsStream => (StatusCodes.Status400BadRequest, Messages.Error_Module_NeedsStream),
            ModuleErrorCodes.PlaceTaken => (StatusCodes.Status409Conflict, Messages.Error_Module_PlaceTaken),
            ModuleErrorCodes.DeclarationChanged => (StatusCodes.Status409Conflict, Messages.Error_Module_DeclarationChanged),
            ModuleErrorCodes.NotWaiting => (StatusCodes.Status409Conflict, Messages.Error_Module_NotWaiting),
            ModuleErrorCodes.NotAccepted => (StatusCodes.Status403Forbidden, Messages.Error_Module_NotAccepted),
            ModuleErrorCodes.RootByKey => (StatusCodes.Status403Forbidden, Messages.Error_Module_RootByKey),
            ModuleErrorCodes.Busy => (StatusCodes.Status429TooManyRequests, Messages.Error_Module_Busy),
            ModuleErrorCodes.Unreachable => (StatusCodes.Status503ServiceUnavailable, Messages.Error_Module_Unreachable),
            ModuleErrorCodes.OutcomeUnknown => (StatusCodes.Status504GatewayTimeout, Messages.Error_Module_OutcomeUnknown),
            ModuleErrorCodes.BadAnswer => (StatusCodes.Status502BadGateway, Messages.Error_Module_BadAnswer),
            _ => throw new InvalidOperationException(refused.Code, refused)
        };
        var context = refused.Code switch
        {
            ModuleErrorCodes.Unreachable => refused.Since?.UtcDateTime.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
            ModuleErrorCodes.OutcomeUnknown or ModuleErrorCodes.BadAnswer => refused.Number,
            _ => refused.About
        };
        return new ApiException(refused.Code, message, status, context: context)
        {
            // It may have been done: nobody sends it again by themselves.
            AnswerLost = refused.Code is ModuleErrorCodes.OutcomeUnknown or ModuleErrorCodes.BadAnswer
        };
    }

    public static ApiException BadAnswer(string? context = null) =>
        new(ModuleErrorCodes.BadAnswer, Messages.Error_Module_BadAnswer, StatusCodes.Status502BadGateway, context: context) { AnswerLost = true };

    /// <summary>The module itself does not know how a change ended.</summary>
    public static ApiException OutcomeUnknown(string code, string text) =>
        new(ModuleErrorCodes.OutcomeUnknown, Messages.Error_Module_OutcomeUnknown, StatusCodes.Status504GatewayTimeout, context: ErrorText.Clean(text))
        {
            AnswerLost = true, ModuleCode = code
        };

    /// <summary>What a module said when it did not do it: the sentence of its own code, with its words as a detail.</summary>
    public static ApiException Failed(string code, string text) =>
        new(ModuleErrorCodes.Failed, ModuleReasons.Sentence(code) ?? Messages.Error_Module_Failed, StatusCodes.Status502BadGateway, context: ErrorText.Clean(text))
        {
            ModuleCode = code
        };

    /// <summary>What a module said, in a sentence of the core: that of its code, if there is one, then its words.</summary>
    public static string Said(ApiException error) => ModuleReasons.Sentence(error.ModuleCode ?? "") is { } sentence ? $"{sentence} {error.Context}" : error.Context ?? error.Message;

    /// <summary>An error on one line, for what keeps no detail (a state, a job): with what the module said.</summary>
    public static string Told(ApiException error) =>
        error is { ModuleCode: not null, Context: { Length: > 0 } said } && said != error.Message ? $"{error.Message} {said}" : error.Message;
}
