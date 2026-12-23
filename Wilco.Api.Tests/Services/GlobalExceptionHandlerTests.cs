using System.Net.Sockets;
using Entities.Models;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Exceptions;
using Npgsql;

namespace Wilco.Api.Tests.Services;

/// <summary>API response to an unhandled exception: PostgreSQL database unavailable = 503 with a clear message, not 500.</summary>
[TestFixture]
public sealed class GlobalExceptionHandlerTests
{
    private static NpgsqlException ConnectionRefused() =>
        new("Failed to connect to 127.0.0.1:5432", new SocketException((int)SocketError.ConnectionRefused));

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Describe_WhenPostgresIsUnreachable_ShouldAnswer503WithAClearMessage", Describe_WhenPostgresIsUnreachable_ShouldAnswer503WithAClearMessage),
            ("Describe_WhenEfCoreWrapsTheConnectionFailure_ShouldAnswer503", Describe_WhenEfCoreWrapsTheConnectionFailure_ShouldAnswer503),
            ("Describe_WhenTheQueryItselfIsRefused_ShouldStayAnInternalError", Describe_WhenTheQueryItselfIsRefused_ShouldStayAnInternalError),
            ("Describe_WhenAValueIsTooLongForItsColumn_ShouldAnswer400WithoutTheColumn", Describe_WhenAValueIsTooLongForItsColumn_ShouldAnswer400WithoutTheColumn),
            ("Describe_WhenTheTextHoldsAnInvalidByteSequence_ShouldAnswer400WithoutTheSql", Describe_WhenTheTextHoldsAnInvalidByteSequence_ShouldAnswer400WithoutTheSql),
            ("Describe_WhenAUniqueConstraintIsViolated_ShouldAnswer409WithoutTheConstraint", Describe_WhenAUniqueConstraintIsViolated_ShouldAnswer409WithoutTheConstraint),
            ("Describe_WhenUnrelatedException_ShouldKeepTheExistingAnswers", Describe_WhenUnrelatedException_ShouldKeepTheExistingAnswers),
            ("Describe_WhenTheErrorWasBuiltInAnotherLanguage_ShouldAnswerInTheRequestLanguage", Describe_WhenTheErrorWasBuiltInAnotherLanguage_ShouldAnswerInTheRequestLanguage),
            ("""Describe_WhenPostgresAnswersATransientError_ShouldAnswer503 ("57P01", "terminating connection due to administrator command")""", () => Describe_WhenPostgresAnswersATransientError_ShouldAnswer503("57P01", "terminating connection due to administrator command")),
            ("""Describe_WhenPostgresAnswersATransientError_ShouldAnswer503 ("53300", "sorry, too many clients already")""", () => Describe_WhenPostgresAnswersATransientError_ShouldAnswer503("53300", "sorry, too many clients already")));

        // Error raised outside a request (read in advance, in French) then rendered for a person in English: the message follows the request.
        void Describe_WhenTheErrorWasBuiltInAnotherLanguage_ShouldAnswerInTheRequestLanguage()
        {
            ApiException error;
            using (new CultureScope(global::Entities.Localization.Languages.FrenchCulture))
            {
                var text = global::Entities.Localization.LocalText.Format(() => global::Entities.Resources.Messages.Error_Proxmox_Unreachable, "dc-a");
                error = new ApiException(ApiErrorCodes.ProxmoxUnreachable, text.ToString(), 503) { Text = text };
            }

            using var _ = new CultureScope(global::Entities.Localization.Languages.EnglishCulture);
            var (_, described) = GlobalExceptionHandler.Describe(error, "trace");

            Assert.That(described.Message, Is.EqualTo("Proxmox \"dc-a\" unreachable."));
        }

        void Describe_WhenPostgresIsUnreachable_ShouldAnswer503WithAClearMessage()
        {
            var (status, error) = GlobalExceptionHandler.Describe(ConnectionRefused(), "trace");

            Assert.Multiple(() =>
            {
                Assert.That(status, Is.EqualTo(503));
                Assert.That(error.Code, Is.EqualTo(ApiErrorCodes.DatabaseUnavailable));
                Assert.That(error.Message, Does.StartWith("Base de données de l'application indisponible").And.Contains("réessayez"));
                Assert.That(error.TraceId, Is.EqualTo("trace"));
            });
        }

        void Describe_WhenEfCoreWrapsTheConnectionFailure_ShouldAnswer503()
        {
            Assert.Multiple(() =>
            {
                Assert.That(GlobalExceptionHandler.Describe(new DbUpdateException("save failed", ConnectionRefused()), "t").Status, Is.EqualTo(503),
                    "DbUpdateException à l'enregistrement");
                Assert.That(GlobalExceptionHandler.Describe(new InvalidOperationException("likely due to a transient failure", ConnectionRefused()), "t").Status,
                    Is.EqualTo(503), "stratégie d'exécution d'EF Core");
            });
        }

        void Describe_WhenTheQueryItselfIsRefused_ShouldStayAnInternalError()
        {
            // A duplicate (23505) is now a 409 (see below): the example of a refused request is an unknown table (42P01).
            var refused = new DbUpdateException("save failed", new PostgresException("relation does not exist", "ERROR", "ERROR", PostgresErrorCodes.UndefinedTable));

            var (status, error) = GlobalExceptionHandler.Describe(refused, "t");

            Assert.Multiple(() =>
            {
                Assert.That(status, Is.EqualTo(500), "la base répond : ce n'est pas une indisponibilité");
                Assert.That(error.Code, Is.EqualTo(ApiErrorCodes.InternalError));
            });
        }

        void Describe_WhenAValueIsTooLongForItsColumn_ShouldAnswer400WithoutTheColumn()
        {
            var tooLong = new DbUpdateException("save failed",
                new PostgresException("value too long for type character varying(128)", "ERROR", "ERROR", PostgresErrorCodes.StringDataRightTruncation));

            var (status, error) = GlobalExceptionHandler.Describe(tooLong, "t");

            Assert.Multiple(() =>
            {
                Assert.That(status, Is.EqualTo(400));
                Assert.That(error.Code, Is.EqualTo(ApiErrorCodes.ValidationError));
                Assert.That(error.Message, Does.Contain("trop longue").And.Not.Contain("128").And.Not.Contain("varying"));
            });
        }

        void Describe_WhenTheTextHoldsAnInvalidByteSequence_ShouldAnswer400WithoutTheSql()
        {
            var nul = new InvalidOperationException("query failed",
                new PostgresException("invalid byte sequence for encoding \"UTF8\": 0x00", "ERROR", "ERROR", PostgresErrorCodes.CharacterNotInRepertoire));

            var (status, error) = GlobalExceptionHandler.Describe(nul, "t");

            Assert.Multiple(() =>
            {
                Assert.That(status, Is.EqualTo(400));
                Assert.That(error.Code, Is.EqualTo(ApiErrorCodes.ValidationError));
                Assert.That(error.Message, Does.Contain("Caractère invalide").And.Not.Contain("0x00").And.Not.Contain("UTF8"));
            });
        }

        void Describe_WhenAUniqueConstraintIsViolated_ShouldAnswer409WithoutTheConstraint()
        {
            var duplicate = new DbUpdateException("save failed",
                new PostgresException("duplicate key value violates unique constraint \"pk_partners\"", "ERROR", "ERROR", PostgresErrorCodes.UniqueViolation));

            var (status, error) = GlobalExceptionHandler.Describe(duplicate, "t");

            Assert.Multiple(() =>
            {
                Assert.That(status, Is.EqualTo(409));
                Assert.That(error.Code, Is.EqualTo(ApiErrorCodes.Conflict));
                Assert.That(error.Message, Does.Contain("existe déjà").And.Not.Contain("pk_partners").And.Not.Contain("duplicate"));
            });
        }

        void Describe_WhenUnrelatedException_ShouldKeepTheExistingAnswers()
        {
            Assert.Multiple(() =>
            {
                Assert.That(GlobalExceptionHandler.Describe(new TimeoutException(), "t").Status, Is.EqualTo(504));
                Assert.That(GlobalExceptionHandler.Describe(new InvalidOperationException("bogue"), "t").Status, Is.EqualTo(500));
                Assert.That(GlobalExceptionHandler.Describe(ApiException.NotFound("absent"), "t").Status, Is.EqualTo(404));
            });
        }

        void Describe_WhenPostgresAnswersATransientError_ShouldAnswer503(string sqlState, string message) =>
            Assert.That(GlobalExceptionHandler.Describe(new PostgresException(message, "FATAL", "FATAL", sqlState), "t").Status, Is.EqualTo(503));
    }

    [Test]
    public void Describe_WhenKestrelRefusesTheBody_ShouldKeepItsStatus()
    {
        var tooLarge = GlobalExceptionHandler.Describe(new Microsoft.AspNetCore.Http.BadHttpRequestException("too large", 413), "t");
        var cut = GlobalExceptionHandler.Describe(new Microsoft.AspNetCore.Http.BadHttpRequestException("unexpected end", 400), "t");

        Assert.Multiple(() =>
        {
            Assert.That(tooLarge.Status, Is.EqualTo(413));
            Assert.That(cut.Status, Is.EqualTo(400));
            Assert.That(cut.Error.Code, Is.EqualTo(ApiErrorCodes.BadRequest));
        });
    }
}
