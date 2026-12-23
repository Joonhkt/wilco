using Wilco.Api.Services;

namespace Wilco.Api.Extensions;

/// <summary>Brand and first launch: name, link and logo read before any sign-in; assistant for the empty database.</summary>
internal static class BrandServiceCollectionExtensions
{
    extension(IServiceCollection services)
    {
        /// <summary>Brand (logo in the database) and first launch (code written in the logs at startup as long as the database is empty).</summary>
        public IServiceCollection AddBrandServices()
        {
            services.AddSingleton<IBrandService, BrandService>();
            // Administration › Export / Import: JSON parts of the configuration.
            services.AddSingleton<IConfigurationTransferService, ConfigurationTransferService>();
            // Full database (pg_dump / pg_restore of the PostgreSQL client of the image), automatic backup and restore.
            services.AddSingleton<IDatabaseEngine, PostgresDatabaseEngine>();
            services.AddSingleton<IConfigurationDatabaseService, ConfigurationDatabaseService>();
            services.AddSingleton<FirstLaunchService>();
            services.AddSingleton<IFirstLaunchService>(sp => sp.GetRequiredService<FirstLaunchService>());
            services.AddHostedService(sp => sp.GetRequiredService<FirstLaunchService>());
            return services;
        }
    }

    extension(WebApplication app)
    {
        /// <summary>
        ///     Public brand, like the name already given by <c>/health/live</c>: the login page and the sidebar need it before
        ///     any sign-in, in Dev mode as with Entra ID. Nothing sensitive: name, support link, logo.
        /// </summary>
        public void MapBrand()
        {
            app.MapGet("/marque", async (IBrandService brand, CancellationToken ct) => Results.Json(await brand.GetAsync(ct))).AllowAnonymous();
            app.MapGet("/marque/logo", async (IBrandService brand, HttpContext context, CancellationToken ct) =>
            {
                if (await brand.LogoAsync(ct) is not { } logo)
                    return Results.NotFound();
                // An uploaded SVG never runs, even opened on its own: sandbox, no resource, type not guessed.
                context.Response.Headers.ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; sandbox";
                context.Response.Headers.XContentTypeOptions = "nosniff";
                return Results.File(logo.Content, logo.ContentType);
            }).AllowAnonymous();
        }
    }
}
