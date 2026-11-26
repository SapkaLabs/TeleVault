using System.Globalization;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using TeleVault.Worker.Storage;

namespace TeleVault.Worker.Browser;

internal static class LocalReaderEndpoints
{
    internal static void MapLocalReaders(this WebApplication app, OwnerBrowserAccess access, LocalReaders readers)
    {
        app.MapPost("/api/v1/access/reader-login", async (HttpRequest request, CancellationToken cancellation) =>
        {
            var input = await BrowserAccessEndpoints.ReadBodyAsync<ReaderLoginRequest>(request, cancellation, BrowserAccessEndpoints.BodyLimit);
            return TypedResults.Ok(readers.SignIn(input.Name, input.Password));
        }).WithName("SignInAsLocalReader").WithSummary("Sign in as a named local reader");

        var endpoints = app.MapGroup("/api/v1/access/readers");
        endpoints.MapGet("", (HttpRequest request, CancellationToken cancellation) =>
        {
            cancellation.ThrowIfCancellationRequested();
            var owner = access.ResolvePrincipal(BrowserAccessEndpoints.Bearer(request));
            return TypedResults.Ok(readers.List(owner));
        }).WithName("ListLocalReaders").WithSummary("List named local readers and their archive grants");

        endpoints.MapGet("/{reader:long:min(1)}", (long reader, HttpRequest request, CancellationToken cancellation) =>
        {
            cancellation.ThrowIfCancellationRequested();
            var owner = access.ResolvePrincipal(BrowserAccessEndpoints.Bearer(request));
            return TypedResults.Ok(readers.Read(owner, reader));
        }).WithName("ReadLocalReader").WithSummary("Read the current grants for one named local reader");

        endpoints.MapPost("", async (HttpRequest request, CancellationToken cancellation) =>
        {
            var owner = access.ResolvePrincipal(BrowserAccessEndpoints.Bearer(request));
            var input = await BrowserAccessEndpoints.ReadBodyAsync<CreateLocalReaderRequest>(request, cancellation, BrowserAccessEndpoints.BodyLimit);
            var reader = readers.Create(owner, input.Name, input.Password, input.Grants);
            return TypedResults.Created($"/api/v1/access/readers/{reader.Id.ToString(CultureInfo.InvariantCulture)}", reader);
        }).WithName("CreateLocalReader").WithSummary("Create a restricted local reader with selected archive grants");

        endpoints.MapPut("/{reader:long:min(1)}", async (long reader, HttpRequest request, CancellationToken cancellation) =>
        {
            var owner = access.ResolvePrincipal(BrowserAccessEndpoints.Bearer(request));
            var input = await BrowserAccessEndpoints.ReadBodyAsync<UpdateLocalReaderRequest>(request, cancellation, BrowserAccessEndpoints.BodyLimit);
            return TypedResults.Ok(readers.Update(owner, reader, input.Revision, input.Active, input.Password, input.Grants));
        }).WithName("UpdateLocalReader").WithSummary("Replace a reader’s grants, password or enabled state");
    }

    /// <summary>The name, initial password and authorized archive targets for a new local reader.</summary>
    private sealed record CreateLocalReaderRequest([property: JsonRequired] string Name, [property: JsonRequired] string Password,
        [property: JsonRequired] LocalReaderGrant[] Grants);

    /// <summary>A revision-checked replacement of a local reader’s access settings.</summary>
    private sealed record UpdateLocalReaderRequest([property: JsonRequired] long Revision, [property: JsonRequired] bool Active,
        [property: JsonRequired] LocalReaderGrant[] Grants, string? Password = null);

    /// <summary>The credentials entered by a named local reader.</summary>
    private sealed record ReaderLoginRequest([property: JsonRequired] string Name, [property: JsonRequired] string Password);

}
