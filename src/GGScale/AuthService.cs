using System;
using System.Threading;
using System.Threading.Tasks;
using GGScale.Json;

namespace GGScale
{
    /// <summary>The result of a successful email verification.</summary>
    public sealed class VerifyResult
    {
        internal VerifyResult(long playerId, bool verified)
        {
            PlayerId = playerId;
            Verified = verified;
        }

        /// <summary>The verified player's id.</summary>
        public long PlayerId { get; }

        /// <summary>True once the email is verified.</summary>
        public bool Verified { get; }
    }

    /// <summary>
    /// A scheduled deletion returned by <see cref="AuthService.RequestDeleteAsync"/>.
    /// The player's data in this project is purged permanently when the
    /// server's grace period ends.
    /// </summary>
    public sealed class PendingDelete
    {
        internal PendingDelete(DateTimeOffset deleteRequestedAt, DateTimeOffset scheduledPurgeAt)
        {
            DeleteRequestedAt = deleteRequestedAt;
            ScheduledPurgeAt = scheduledPurgeAt;
        }

        /// <summary>When the deletion was requested.</summary>
        public DateTimeOffset DeleteRequestedAt { get; }

        /// <summary>When the server purges the data.</summary>
        public DateTimeOffset ScheduledPurgeAt { get; }
    }

    /// <summary>
    /// The /v1/auth operations that are not authentication strategies —
    /// signup, verification, refresh, logout, account linking, password
    /// management, self-disable, and data deletion. Reach it via
    /// <see cref="GGScaleClient.Auth"/>.
    /// </summary>
    public sealed class AuthService
    {
        private readonly ITransport _transport;
        private readonly string _apiKey;
        private readonly GGScaleClient? _client;

        internal AuthService(ITransport transport, string apiKey, GGScaleClient? client = null)
        {
            _transport = transport;
            _apiKey = apiKey;
            _client = client;
        }

        private GGScaleClient Client =>
            _client ?? throw new InvalidOperationException("ggscale: this operation requires the full client");

        /// <summary>
        /// Registers a new player. The server mails a verification code and
        /// answers 202; call <see cref="VerifyAsync"/> with that code and the
        /// password before the player can log in. The server keeps the
        /// password that <see cref="VerifyAsync"/> sends.
        /// </summary>
        public Task SignupAsync(string email, string password, CancellationToken cancellationToken = default)
        {
            return _transport.CallAsync(new GGRequest
            {
                Method = "POST",
                Path = "/v1/auth/signup",
                Operation = "POST /v1/auth/signup",
                ApiKey = _apiKey,
                Body = JsonValue.NewObject()
                    .Set("email", JsonValue.Of(email))
                    .Set("password", JsonValue.Of(password)),
            }, cancellationToken);
        }

        /// <summary>
        /// Completes email verification with the mailed code and a password.
        /// With no session on the client it finishes a
        /// <see cref="SignupAsync"/>: the server creates the player and
        /// <paramref name="password"/> becomes its password. With a session
        /// it puts the email on the signed-in player (after
        /// <see cref="LinkEmailAsync"/> or a profile email change,
        /// <see cref="ProfilePatch.Email"/>) and sends the session token; a
        /// player that has a password must pass its current password. To
        /// create a separate player while signed in, clear the session
        /// first. A wrong password fails like a wrong code (400 "invalid
        /// email or code") and uses one attempt. When no player account has
        /// the address, the server makes one and links the player to it.
        /// When a player account has it already, the player gets no link: an
        /// invite from the studio links it. When that player account is
        /// banned in the tenant, the call fails with 403 and changes nothing.
        /// </summary>
        /// <param name="email">The address the code was mailed to.</param>
        /// <param name="code">The code from the verification email.</param>
        /// <param name="password">
        /// The password to set (signup, or link on a player with no
        /// password), or the player's current password (profile email
        /// change).
        /// </param>
        /// <param name="steamTicket">
        /// A fresh Steam session ticket (hex). A signed-in player that signs
        /// in with Steam and has no password must prove that identity again
        /// (400 when absent, 403 when it is for a different account).
        /// </param>
        /// <param name="customToken">
        /// A fresh custom token, for a signed-in player that signs in with a
        /// custom token and has no password.
        /// </param>
        /// <param name="cancellationToken">Cancels the request.</param>
        public async Task<VerifyResult> VerifyAsync(string email, string code, string password, string? steamTicket = null, string? customToken = null, CancellationToken cancellationToken = default)
        {
            var body = JsonValue.NewObject()
                .Set("email", JsonValue.Of(email))
                .Set("code", JsonValue.Of(code))
                .Set("password", JsonValue.Of(password));
            if (!string.IsNullOrEmpty(steamTicket))
            {
                body.Set("steam_ticket", JsonValue.Of(steamTicket!));
            }
            if (!string.IsNullOrEmpty(customToken))
            {
                body.Set("custom_token", JsonValue.Of(customToken!));
            }
            var request = new GGRequest
            {
                Method = "POST",
                Path = "/v1/auth/verify",
                Operation = "POST /v1/auth/verify",
                ApiKey = _apiKey,
                Body = body,
            };
            var value = _client?.Session != null
                ? await _client.CallProtectedAsync(request, cancellationToken).ConfigureAwait(false)
                : (await _transport.CallAsync(request, cancellationToken).ConfigureAwait(false)).Value;
            return new VerifyResult(value.OptLong("player_id"), value.OptBool("verified"));
        }

        /// <summary>
        /// Exchanges a refresh token for a new session. The previous refresh
        /// token is revoked server-side.
        /// </summary>
        public async Task<Session> RefreshAsync(string refreshToken, CancellationToken cancellationToken = default)
        {
            var resp = await _transport.CallAsync(new GGRequest
            {
                Method = "POST",
                Path = "/v1/auth/refresh",
                Operation = "POST /v1/auth/refresh",
                ApiKey = _apiKey,
                Body = JsonValue.NewObject().Set("refresh_token", JsonValue.Of(refreshToken)),
            }, cancellationToken).ConfigureAwait(false);
            return Session.FromJson(resp.Value);
        }

        /// <summary>
        /// Ends the session of the given refresh token. When the token is the
        /// client's own, the client also clears its session. Send the newest
        /// refresh token only: the server treats a token that a refresh
        /// already replaced as stolen and ends every session of the player in
        /// the game, this client's too.
        /// </summary>
        public async Task LogoutAsync(string refreshToken, CancellationToken cancellationToken = default)
        {
            await _transport.CallAsync(new GGRequest
            {
                Method = "POST",
                Path = "/v1/auth/logout",
                Operation = "POST /v1/auth/logout",
                ApiKey = _apiKey,
                Body = JsonValue.NewObject().Set("refresh_token", JsonValue.Of(refreshToken)),
            }, cancellationToken).ConfigureAwait(false);
            if (_client?.Session?.RefreshToken == refreshToken)
            {
                _client.SetSession(null);
            }
        }

        /// <summary>
        /// Attaches email/password credentials to the current (anonymous)
        /// player so the identity survives device changes. The server
        /// mails a verification code and answers 202; finish with
        /// <see cref="VerifyAsync"/>, the code, and this password. IsConflict
        /// when the player already has credentials or the email is taken.
        /// Requires a player session.
        /// </summary>
        public Task LinkEmailAsync(string email, string password, CancellationToken cancellationToken = default)
        {
            return Client.CallProtectedAsync(new GGRequest
            {
                Method = "POST",
                Path = "/v1/auth/link",
                Operation = "POST /v1/auth/link",
                Body = JsonValue.NewObject()
                    .Set("email", JsonValue.Of(email))
                    .Set("password", JsonValue.Of(password)),
            }, cancellationToken);
        }

        /// <summary>
        /// Attaches a Steam identity (hex-encoded session ticket) to the
        /// current player. A player that has a password must pass it as
        /// <paramref name="password"/> (400 when absent, 403 when wrong).
        /// IsConflict when the player's identity cannot be replaced, the
        /// Steam account is already linked elsewhere, or the player has an
        /// email or a linked account and no password. Requires a player
        /// session.
        /// </summary>
        public Task LinkSteamAsync(string ticket, string? password = null, CancellationToken cancellationToken = default)
        {
            var body = JsonValue.NewObject().Set("ticket", JsonValue.Of(ticket));
            if (!string.IsNullOrEmpty(password))
            {
                body.Set("password", JsonValue.Of(password!));
            }
            return Client.CallProtectedAsync(new GGRequest
            {
                Method = "POST",
                Path = "/v1/auth/link/steam",
                Operation = "POST /v1/auth/link/steam",
                Body = body,
            }, cancellationToken);
        }

        /// <summary>
        /// Changes the calling player's password. Requires a player
        /// session and the current password. The server then ends every
        /// session of the player, this one too, so the client clears its
        /// session on success. Sign in again with the new password.
        /// </summary>
        public async Task ChangePasswordAsync(string currentPassword, string newPassword, CancellationToken cancellationToken = default)
        {
            await Client.CallProtectedAsync(new GGRequest
            {
                Method = "POST",
                Path = "/v1/auth/password",
                Operation = "POST /v1/auth/password",
                Body = JsonValue.NewObject()
                    .Set("current_password", JsonValue.Of(currentPassword))
                    .Set("new_password", JsonValue.Of(newPassword)),
            }, cancellationToken).ConfigureAwait(false);
            Client.SetSession(null);
        }

        /// <summary>
        /// Disables the calling player's account and revokes every
        /// session, so the client clears its session on success. The client
        /// cannot undo it; only tenant support can enable the player again.
        /// Requires a player session. Credentialed accounts must
        /// re-authenticate with their password (400 when omitted, 403 when
        /// wrong); passwordless players (e.g. anonymous) disable on the
        /// session alone, so pass null.
        /// </summary>
        public async Task DisableAsync(string? password = null, CancellationToken cancellationToken = default)
        {
            var body = JsonValue.NewObject();
            if (!string.IsNullOrEmpty(password))
            {
                body.Set("password", JsonValue.Of(password!));
            }
            await Client.CallProtectedAsync(new GGRequest
            {
                Method = "POST",
                Path = "/v1/auth/disable",
                Operation = "POST /v1/auth/disable",
                Body = body,
            }, cancellationToken).ConfigureAwait(false);
            Client.SetSession(null);
        }

        /// <summary>
        /// Schedules permanent deletion of the calling player's data in this
        /// project. The server revokes every session, so the client clears
        /// its session on success. Data in other projects and the player
        /// account stay. Credentialed players must send their password;
        /// anonymous players pass null. Players with credentials can call
        /// <see cref="CancelDeleteAsync"/> until the purge runs. A second
        /// request throws with IsConflict. Requires a player session.
        /// </summary>
        public async Task<PendingDelete> RequestDeleteAsync(string? password, CancellationToken cancellationToken = default)
        {
            var body = JsonValue.NewObject();
            if (!string.IsNullOrEmpty(password))
            {
                body.Set("password", JsonValue.Of(password!));
            }
            var resp = await Client.CallProtectedAsync(new GGRequest
            {
                Method = "POST",
                Path = "/v1/auth/delete",
                Operation = "POST /v1/auth/delete",
                Body = body,
            }, cancellationToken).ConfigureAwait(false);
            Client.SetSession(null);
            return new PendingDelete(
                resp.OptTime("delete_requested_at") ?? DateTimeOffset.MinValue,
                resp.OptTime("scheduled_purge_at") ?? DateTimeOffset.MinValue);
        }

        /// <summary>
        /// Cancels a pending deletion and enables sign-in again. It takes the
        /// email and password, not a session, because
        /// <see cref="RequestDeleteAsync"/> revoked every session. The server
        /// answers 404 (IsNotFound) for an unknown email, a wrong password,
        /// and no pending deletion, so a failure tells nothing about the
        /// account. When the game's team requested the deletion, the server
        /// answers 403 and the exception has IsDeleteRequestedByTeam set:
        /// only the team can cancel it.
        /// </summary>
        public Task CancelDeleteAsync(string email, string password, CancellationToken cancellationToken = default)
        {
            return _transport.CallAsync(new GGRequest
            {
                Method = "POST",
                Path = "/v1/auth/delete/cancel",
                Operation = "POST /v1/auth/delete/cancel",
                ApiKey = _apiKey,
                Body = JsonValue.NewObject()
                    .Set("email", JsonValue.Of(email))
                    .Set("password", JsonValue.Of(password)),
            }, cancellationToken);
        }

        /// <summary>
        /// Starts an in-client password reset: the server mails a reset
        /// code and always answers 202, so the answer does not show whether
        /// the account exists. A player with no password gets a code only
        /// when an invite made it, so the reset gives that player its first
        /// password. A player that signs in with Steam or a custom token gets
        /// no code. No player session needed.
        /// </summary>
        public Task RequestPasswordResetAsync(string email, CancellationToken cancellationToken = default)
        {
            return _transport.CallAsync(new GGRequest
            {
                Method = "POST",
                Path = "/v1/auth/password-reset",
                Operation = "POST /v1/auth/password-reset",
                ApiKey = _apiKey,
                Body = JsonValue.NewObject().Set("email", JsonValue.Of(email)),
            }, cancellationToken);
        }

        /// <summary>
        /// Completes a password reset with the mailed code, and the server
        /// ends every session of the player. No player session needed. A
        /// reset works only for a verified email; a person whose signup is
        /// not verified yet signs up again.
        /// </summary>
        public Task ConfirmPasswordResetAsync(string email, string code, string newPassword, CancellationToken cancellationToken = default)
        {
            return _transport.CallAsync(new GGRequest
            {
                Method = "POST",
                Path = "/v1/auth/password-reset/confirm",
                Operation = "POST /v1/auth/password-reset/confirm",
                ApiKey = _apiKey,
                Body = JsonValue.NewObject()
                    .Set("email", JsonValue.Of(email))
                    .Set("code", JsonValue.Of(code))
                    .Set("new_password", JsonValue.Of(newPassword)),
            }, cancellationToken);
        }

        /// <summary>
        /// Re-sends the signup verification mail; always answers 202. No
        /// player session needed.
        /// </summary>
        public Task ResendVerificationAsync(string email, CancellationToken cancellationToken = default)
        {
            return _transport.CallAsync(new GGRequest
            {
                Method = "POST",
                Path = "/v1/auth/verify/resend",
                Operation = "POST /v1/auth/verify/resend",
                ApiKey = _apiKey,
                Body = JsonValue.NewObject().Set("email", JsonValue.Of(email)),
            }, cancellationToken);
        }
    }
}
