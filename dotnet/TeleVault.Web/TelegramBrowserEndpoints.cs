using TeleVault.Application;
using TeleVault.Contracts;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using TeleVault.Worker.Storage;
using TeleVault.Worker.Telegram;
using static TeleVault.Worker.Browser.BrowserAccessEndpoints;

namespace TeleVault.Worker.Browser;

internal static class TelegramBrowserEndpoints
{
    internal static void MapTelegramBrowser(this WebApplication app, OwnerBrowserAccess access, TelegramOperations operations,
        CapturePolicyOperations policy, ArchiveErasure erasure)
    {
        var telegram = app.MapGroup("/api/v1/telegram");

        telegram.MapGet("/setup", (HttpRequest request, CancellationToken _) =>
        {
            var principal = access.ResolvePrincipal(Bearer(request));
            return TypedResults.Ok(operations.Setup(principal, principal.Workspace));
        })
            .WithName("GetTelegramSetup").WithSummary("Read the protected registration and account status");

        telegram.MapPut("/setup", async (HttpRequest request, CancellationToken cancellation) =>
        {
            var grant = access.ResolvePrincipal(Bearer(request));
            var input = await ReadBodyAsync<RegisterTelegramRequest>(request, cancellation);
            operations.Register(grant, grant.Workspace, input.ApiId, input.ApiHash);
            return TypedResults.NoContent();
        }).WithName("RegisterTelegramApplication").WithSummary("Save the owner's Telegram application registration");

        telegram.MapPost("/accounts", async (HttpRequest request, CancellationToken cancellation) =>
        {
            var grant = access.ResolvePrincipal(Bearer(request));
            var input = await ReadBodyAsync<CreateAccountRequest>(request, cancellation);
            return TypedResults.Created("/api/v1/telegram/setup", operations.CreateAccount(grant, grant.Workspace, input.Name));
        }).WithName("CreateTelegramAccount").WithSummary("Create a named Telegram account in the owner workspace");

        telegram.MapPost("/accounts/{account:long}/login-attempts", async (long account, HttpRequest request, CancellationToken cancellation) =>
        {
            var grant = access.ResolvePrincipal(Bearer(request));
            var input = await ReadBodyAsync<BeginLoginRequest>(request, cancellation);
            return TypedResults.Accepted((string?)null, operations.Begin(grant, Scope(grant, account), input.Phone));
        }).WithName("BeginTelegramLogin").WithSummary("Start a durable Telegram sign-in attempt");

        telegram.MapPost("/accounts/{account:long}/login-attempts/{attempt}", async (long account, string attempt,
            HttpRequest request, CancellationToken cancellation) =>
        {
            var grant = access.ResolvePrincipal(Bearer(request));
            if (!Guid.TryParseExact(attempt, "N", out Guid id))
                throw new KeyNotFoundException("The Telegram login attempt was not found.");
            var input = await ReadBodyAsync<AdvanceLoginRequest>(request, cancellation);
            TelegramLoginAction command = input switch
            {
                AdvanceLoginRequest.SubmitCode code => new TelegramLoginAction.Code(code.Code),
                AdvanceLoginRequest.SubmitPassword password => new TelegramLoginAction.Password(password.Password),
                AdvanceLoginRequest.Resend => new TelegramLoginAction.Resend(),
                AdvanceLoginRequest.RetrySend => new TelegramLoginAction.RetrySend(),
                AdvanceLoginRequest.Cancel => new TelegramLoginAction.Cancel(),
                _ => throw new ArgumentException("Unsupported Telegram login action."),
            };
            return TypedResults.Accepted((string?)null, operations.Advance(grant, Scope(grant, account), id, command));
        }).WithName("AdvanceTelegramLogin").WithSummary("Submit or cancel a Telegram login challenge");

        telegram.MapPost("/accounts/{account:long}/control", async (long account, HttpRequest request, CancellationToken cancellation) =>
        {
            var grant = access.ResolvePrincipal(Bearer(request));
            var input = await ReadBodyAsync<string>(request, cancellation);
            TelegramAccountControl control = input switch
            {
                "pause" => TelegramAccountControl.Pause,
                "resume" => TelegramAccountControl.Resume,
                "disconnect" => TelegramAccountControl.Disconnect,
                "retry_revocation" => TelegramAccountControl.RetryRevocation,
                "retry_verification" => TelegramAccountControl.RetryVerification,
                _ => throw new ArgumentException("Unsupported Telegram account control."),
            };
            return TypedResults.Accepted((string?)null, operations.Control(grant, Scope(grant, account), control));
        }).WithName("ControlTelegramAccount").WithSummary("Pause, resume or disconnect one Telegram account");

        telegram.MapPost("/accounts/{account:long}/archive-erasure", async (long account, HttpRequest request, CancellationToken cancellation) =>
        {
            var grant = access.ResolvePrincipal(Bearer(request));
            var input = await ReadBodyAsync<EraseArchiveRequest>(request, cancellation, 2048);
            var result = new EraseArchiveResponse(erasure.Delete(grant, Scope(grant, account), input.Revision, input.Confirmation, cancellation));
            return result.State == ArchiveErasureResult.Complete ? (IResult)TypedResults.Ok(result)
                : TypedResults.Accepted((string?)null, result);
        }).WithName("EraseDisconnectedAccountArchive").WithSummary("Erase one confirmed, disconnected account archive and its local files")
            .Produces<EraseArchiveResponse>(StatusCodes.Status200OK).Produces<EraseArchiveResponse>(StatusCodes.Status202Accepted)
            .Produces(StatusCodes.Status400BadRequest).Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status404NotFound).Produces(StatusCodes.Status409Conflict);

        telegram.MapGet("/accounts/{account:long}/policy", (long account, long? after, string? search,
            HttpRequest request, CancellationToken _) =>
        {
            var principal = access.ResolvePrincipal(Bearer(request));
            return TypedResults.Ok(policy.ReadSelection(principal, Scope(principal, account), after ?? 0, search ?? string.Empty));
        })
            .WithName("GetTelegramChatPolicy").WithSummary("Read one page of the account's chat catalog");

        telegram.MapPost("/accounts/{account:long}/discovery", async Task<Results<Ok<DiscoveryResponse>, JsonHttpResult<DiscoveryFailureResponse>>> (
            long account, HttpRequest request, CancellationToken cancellation) =>
        {
            var grant = access.ResolvePrincipal(Bearer(request));
            var input = await ReadBodyAsync<DiscoverChatsRequest>(request, cancellation);
            try
            {
                return TypedResults.Ok(new DiscoveryResponse(await operations.DiscoverAsync(grant, Scope(grant, account), input.Restart, cancellation)));
            }
            catch (TelegramDiscoveryUnavailableException error)
            {
                grant.Admit(() => true);
                return TypedResults.Json(new DiscoveryFailureResponse(error.Problem, error.RpcCode, error.RetryAfterSeconds),
                    statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        }).WithName("DiscoverTelegramChats").WithSummary("Discover named chats in the authorized Telegram account")
            .Produces<DiscoveryFailureResponse>(StatusCodes.Status503ServiceUnavailable);

        telegram.MapPut("/accounts/{account:long}/selection", async (long account, HttpRequest request, CancellationToken cancellation) =>
        {
            var grant = access.ResolvePrincipal(Bearer(request));
            var input = await ReadBodyAsync<SetSelectionsRequest>(request, cancellation, BodyLimit);
            return TypedResults.Ok(policy.SaveSelection(grant, Scope(grant, account), input.ExpectedRevision, input.Edits));
        }).WithName("SetTelegramChatSelection").WithSummary("Change task selection at the expected capture policy revision");

        app.MapPut("/api/v1/accounts/{account:long}/chats/{chat:long}/selection", async (long account, long chat,
            HttpRequest request, CancellationToken cancellation) =>
        {
            var grant = access.ResolvePrincipal(Bearer(request));
            var input = await ReadBodyAsync<SetSelectionRequest>(request, cancellation);
            return TypedResults.Ok(policy.SaveSelection(grant, Scope(grant, account), input.ExpectedRevision, [new TelegramSelectionEdit(chat, input.Selected)]));
        }).WithName("SetChatSelection").WithSummary("Change selection of one chat at the expected capture policy revision");
    }

    private static AccountArchive Scope(Principal principal, long account) => new(principal.Workspace, account);

    /// <summary>The Telegram application credentials supplied privately by the owner.</summary>
    private sealed record RegisterTelegramRequest(int ApiId, string ApiHash)
    {
        public override string ToString() => nameof(RegisterTelegramRequest);
    }

    /// <summary>The display name for a new Telegram account.</summary>
    private sealed record CreateAccountRequest(string Name);
    private sealed record EraseArchiveRequest(long Revision, string Confirmation);
    private sealed record EraseArchiveResponse(ArchiveErasureResult State);

    /// <summary>The phone number for a new Telegram sign-in attempt.</summary>
    private sealed record BeginLoginRequest(string Phone)
    {
        public override string ToString() => nameof(BeginLoginRequest);
    }

    /// <summary>An action for the active Telegram login attempt.</summary>
    [JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
    [JsonDerivedType(typeof(SubmitCode), "code")]
    [JsonDerivedType(typeof(SubmitPassword), "password")]
    [JsonDerivedType(typeof(Resend), "resend")]
    [JsonDerivedType(typeof(RetrySend), "retry_send")]
    [JsonDerivedType(typeof(Cancel), "cancel")]
    private abstract record AdvanceLoginRequest
    {
        internal sealed record SubmitCode(string Code) : AdvanceLoginRequest;
        internal sealed record SubmitPassword(string Password) : AdvanceLoginRequest;
        internal sealed record Resend : AdvanceLoginRequest;
        internal sealed record RetrySend : AdvanceLoginRequest;
        internal sealed record Cancel : AdvanceLoginRequest;
        public sealed override string ToString() => GetType().Name;
    }

    /// <summary>Whether to restart chat discovery or continue the current page sequence.</summary>
    private sealed record DiscoverChatsRequest(bool Restart);

    /// <summary>Whether another page of discovered chats is available.</summary>
    /// <summary>Allowlisted discovery failure details suitable for the local browser.</summary>
    private sealed record DiscoveryFailureResponse(TelegramDiscoveryProblem Problem, int? RpcCode, int? RetryAfterSeconds);
    private sealed record DiscoveryResponse(bool More);

    /// <summary>One selection change with its expected policy revision.</summary>
    private sealed record SetSelectionRequest(bool Selected, long ExpectedRevision);

    /// <summary>A batch of selection changes with their shared expected policy revision.</summary>
    private sealed record SetSelectionsRequest(long ExpectedRevision, IReadOnlyList<TelegramSelectionEdit> Edits);
}
