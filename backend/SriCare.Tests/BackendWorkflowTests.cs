using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Npgsql;
using SriCare.Contracts;
using SriCare.Hosting;
using Xunit;

namespace SriCare.Tests;

public sealed class BackendFactAttribute : FactAttribute
{
    public BackendFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("SRICARE_TEST_BASE") is null)
            Skip = "Run against the isolated seeded seven-service verification stack.";
    }
}

public sealed class BackendWorkflowTests
{
    private static readonly string Root = Environment.GetEnvironmentVariable("SRICARE_TEST_BASE") ?? "";
    private static readonly string Password = "Fictional-Test!2026";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private const string Identity = "identity";
    private const string Customer = "customer";
    private const string Core = "core";
    private const string Payment = "payment";
    private const string Notifications = "notification";
    private const string Gateway = "gateway";
    private const string Internal = "/internal/v1";
    private const string Dev = Internal + "/development";
    private const string Auth = "/api/v1/auth";
    private const string Mobile = "+94700000001";
    private const string SecondMobile = "+94700000003";

    [BackendFact]
    public async Task CustomerLifecycleUsesRealDatabaseConstraintsAndMockProviders()
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(25) };
        foreach (var service in new[] { Identity, Customer, Core, Payment, Notifications, Gateway, "provisioning" })
        {
            await SendAsync(http, service, HttpMethod.Get, "/health/live");
            await SendAsync(http, service, HttpMethod.Get, "/health/ready");
        }

        // Internal authentication, subscriber verification and ownership.
        await SendAsync(http, Customer, HttpMethod.Post, Internal + "/subscribers/verify", new { mobileNumber = Mobile }, expected: HttpStatusCode.Unauthorized);
        var verified = await SendAsync(http, Customer, HttpMethod.Post, Internal + "/subscribers/verify",
            new { mobileNumber = "070 000 0001" }, useInternal: true);
        Assert.Equal(DemoData.CustomerOne, verified.GetProperty("customerId").GetGuid());
        await SendAsync(http, Customer, HttpMethod.Post, Internal + "/subscribers/verify-ownership",
            new { customerId = DemoData.CustomerTwo, subscriberId = DemoData.SubscriberOne }, expected: HttpStatusCode.NotFound, useInternal: true);
        await SendAsync(http, Customer, HttpMethod.Get, "/api/v1/customers/me", expected: HttpStatusCode.Unauthorized);

        // Unknown and expired challenges have the same public response as invalid OTPs.
        var unknown = await RequestOtpAsync(http, "+94709999999");
        await SendAsync(http, Identity, HttpMethod.Post, Auth + "/register/verify-otp",
            new { challengeId = unknown, code = "000000" }, expected: HttpStatusCode.BadRequest);

        var expired = await RequestOtpAsync(http, "+94700000002");
        var expiringNotice = await ReadSecretAsync(http, MessageTypes.SendOtp, "+94700000002");
        await ExpireChallengeAsync(expired);
        await SendAsync(http, Identity, HttpMethod.Post, Auth + "/register/verify-otp",
            new { challengeId = expired, code = expiringNotice }, expected: HttpStatusCode.BadRequest);
        await ResetChallengeCooldownAsync(expired);

        var challenge = await RequestOtpAsync(http, Mobile);
        var code = await ReadSecretAsync(http, MessageTypes.SendOtp, Mobile);
        var wrong = code == "000000" ? "111111" : "000000";
        await SendAsync(http, Identity, HttpMethod.Post, Auth + "/register/verify-otp",
            new { challengeId = challenge, code = wrong }, expected: HttpStatusCode.BadRequest);
        var authorization = (await SendAsync(http, Identity, HttpMethod.Post, Auth + "/register/verify-otp",
            new { challengeId = challenge, code })).GetProperty("registrationToken").GetString();
        await SendAsync(http, Identity, HttpMethod.Post, Auth + "/register/verify-otp",
            new { challengeId = challenge, code }, expected: HttpStatusCode.BadRequest);
        await SendAsync(http, Identity, HttpMethod.Post, Auth + "/register/complete",
            new { registrationToken = authorization, password = Password }, expected: HttpStatusCode.NoContent);
        await SendAsync(http, Identity, HttpMethod.Post, Auth + "/register/complete",
            new { registrationToken = authorization, password = Password }, expected: HttpStatusCode.BadRequest);
        var duplicate = await RequestOtpAsync(http, Mobile);
        await SendAsync(http, Identity, HttpMethod.Post, Auth + "/register/verify-otp",
            new { challengeId = duplicate, code }, expected: HttpStatusCode.BadRequest);

        var login = await LoginAsync(http, Mobile, Password);
        var refresh = login.GetProperty("refreshToken").GetString();
        var rotated = await SendAsync(http, Identity, HttpMethod.Post, Auth + "/refresh", new { refreshToken = refresh });
        Assert.NotEqual(refresh, rotated.GetProperty("refreshToken").GetString());
        await SendAsync(http, Identity, HttpMethod.Post, Auth + "/refresh", new { refreshToken = refresh }, expected: HttpStatusCode.Unauthorized);
        await SendAsync(http, Identity, HttpMethod.Post, Auth + "/forgot-password", new { mobileNumber = Mobile }, expected: HttpStatusCode.Accepted);
        var reset = await ReadSecretAsync(http, MessageTypes.SendPasswordResetNotification, Mobile);
        var racingRefresh = http.PostAsJsonAsync(Url(Identity, Auth + "/refresh"),
            new { refreshToken = rotated.GetProperty("refreshToken").GetString() });
        await SendAsync(http, Identity, HttpMethod.Post, Auth + "/reset-password",
            new { userName = Mobile, resetToken = reset, newPassword = "Replacement-Test!2026" }, expected: HttpStatusCode.NoContent);
        using var concurrentResponse = await racingRefresh;
        if (concurrentResponse.StatusCode == HttpStatusCode.OK)
        {
            var concurrentTokens = await concurrentResponse.Content.ReadFromJsonAsync<JsonElement>();
            await SendAsync(http, Identity, HttpMethod.Post, Auth + "/refresh",
                new { refreshToken = concurrentTokens.GetProperty("refreshToken").GetString() }, expected: HttpStatusCode.Unauthorized);
        }
        else Assert.Equal(HttpStatusCode.Unauthorized, concurrentResponse.StatusCode);
        await SendAsync(http, Identity, HttpMethod.Post, Auth + "/refresh",
            new { refreshToken = rotated.GetProperty("refreshToken").GetString() }, expected: HttpStatusCode.Unauthorized);
        var recovered = await LoginAsync(http, Mobile, "Replacement-Test!2026");
        var token = recovered.GetProperty("accessToken").GetString()!;
        await SendAsync(http, Identity, HttpMethod.Post, Auth + "/change-password",
            new { currentPassword = "Replacement-Test!2026", newPassword = Password }, token, HttpStatusCode.NoContent);
        var finalLogin = await LoginAsync(http, Mobile, Password);
        await SendAsync(http, Identity, HttpMethod.Post, Auth + "/logout",
            new { refreshToken = finalLogin.GetProperty("refreshToken").GetString() }, expected: HttpStatusCode.NoContent);

        var profile = await SendAsync(http, Customer, HttpMethod.Get, "/api/v1/customers/me", token: token);
        Assert.Equal(DemoData.CustomerOne, profile.GetProperty("id").GetGuid());
        var updated = await SendAsync(http, Customer, HttpMethod.Put, "/api/v1/customers/me",
            new { firstName = "Dilani", lastName = "Perera", email = "dilani.updated@example.test" }, token);
        Assert.Equal("dilani.updated@example.test", updated.GetProperty("email").GetString());
        var subscribers = await SendAsync(http, Customer, HttpMethod.Get, "/api/v1/customers/me/subscribers", token: token);
        Assert.Equal(2, subscribers.GetProperty("items").GetArrayLength());
        var secondChallenge = await RequestOtpAsync(http, SecondMobile);
        var secondSecret = await ReadSecretAsync(http, MessageTypes.SendOtp, SecondMobile);
        var secondTicket = (await SendAsync(http, Identity, HttpMethod.Post, Auth + "/register/verify-otp",
            new { challengeId = secondChallenge, code = secondSecret })).GetProperty("registrationToken").GetString();
        await SendAsync(http, Identity, HttpMethod.Post, Auth + "/register/complete",
            new { registrationToken = secondTicket, password = Password }, expected: HttpStatusCode.NoContent);
        var secondToken = (await LoginAsync(http, SecondMobile, Password)).GetProperty("accessToken").GetString()!;
        var adminPassword = Environment.GetEnvironmentVariable("SRICARE_TEST_ADMIN")!;
        var adminToken = (await LoginAsync(http, "demo.admin", adminPassword)).GetProperty("accessToken").GetString()!;

        var catalog = await SendAsync(http, Core, HttpMethod.Get, "/api/v1/catalog/services");
        Assert.True(catalog.GetProperty("items").GetArrayLength() >= 6);
        var product = catalog.GetProperty("items").EnumerateArray().Single(x => x.GetProperty("name").GetString() == "Everyday 20 GB").GetProperty("id").GetGuid();
        var activation = new { subscriberId = DemoData.SubscriberTwo, serviceProductId = product };
        await SendAsync(http, Core, HttpMethod.Post, "/api/v1/subscriptions/activate", activation, secondToken, HttpStatusCode.NotFound);
        var active = await SendAsync(http, Core, HttpMethod.Post, "/api/v1/subscriptions/activate", activation, token);
        Assert.Equal("Succeeded", active.GetProperty("status").GetString());
        await SendAsync(http, Core, HttpMethod.Post, "/api/v1/subscriptions/activate", activation, token, HttpStatusCode.Conflict);
        var serviceId = active.GetProperty("subscriptionId").GetGuid();
        var deactivate = await SendAsync(http, Core, HttpMethod.Post, $"/api/v1/subscriptions/{serviceId}/deactivate", token: token);
        Assert.Equal("Succeeded", deactivate.GetProperty("status").GetString());
        await SendAsync(http, Core, HttpMethod.Get, $"/api/v1/subscriptions/{serviceId}/history", token: secondToken, expected: HttpStatusCode.NotFound);
        var failProduct = catalog.GetProperty("items").EnumerateArray().Single(x => x.GetProperty("name").GetString() == "Caller Melody").GetProperty("id").GetGuid();
        var failure = await SendAsync(http, Core, HttpMethod.Post, "/api/v1/subscriptions/activate",
            new { subscriberId = DemoData.SubscriberTwo, serviceProductId = failProduct }, token, HttpStatusCode.UnprocessableEntity);
        Assert.Equal("Failed", failure.GetProperty("status").GetString());

        var generation = new { customerId = DemoData.CustomerOne, subscriberId = DemoData.SubscriberTwo,
            month = DateOnly.FromDateTime(DateTime.UtcNow) };
        var bill = await SendAsync(http, Core, HttpMethod.Post, "/api/v1/admin/bills/generate", generation, adminToken);
        var billId = bill.GetProperty("id").GetGuid();
        Assert.Equal(1140m, bill.GetProperty("outstandingAmount").GetDecimal());
        var current = await SendAsync(http, Core, HttpMethod.Get, "/api/v1/bills/current", token: token);
        Assert.Contains(current.GetProperty("items").EnumerateArray(), x => x.GetProperty("id").GetGuid() == billId);
        var repeatedBill = await SendAsync(http, Core, HttpMethod.Post, "/api/v1/admin/bills/generate", generation, adminToken);
        Assert.Equal(billId, repeatedBill.GetProperty("id").GetGuid());
        var before = await OutstandingAsync(http, token);
        await SendAsync(http, Core, HttpMethod.Get, $"/api/v1/bills/{billId}", token: secondToken, expected: HttpStatusCode.NotFound);
        Assert.True((await SendAsync(http, Core, HttpMethod.Get, "/api/v1/bills/history", token: token))
            .GetProperty("items").GetArrayLength() >= 2);

        var paymentInput = new { billId };
        await SendAsync(http, Payment, HttpMethod.Post, "/api/v1/payments", new { billId = Guid.NewGuid() }, token,
            HttpStatusCode.NotFound, idempotencyKey: "missing");
        await SendAsync(http, Payment, HttpMethod.Post, "/api/v1/payments", paymentInput, secondToken,
            HttpStatusCode.NotFound, idempotencyKey: "wrong-customer");
        var abandoned = await SendAsync(http, Payment, HttpMethod.Post, "/api/v1/payments", paymentInput, token,
            HttpStatusCode.Accepted, idempotencyKey: "cancelled-payment");
        var abandonedId = abandoned.GetProperty("id").GetGuid();
        await SendAsync(http, Gateway, HttpMethod.Post, $"/api/v1/gateway/payments/{abandonedId}/simulate",
            new { outcome = "Cancelled", deliverWebhook = false }, useInternal: true);
        var localStatus = await SendAsync(http, Payment, HttpMethod.Get, $"/api/v1/payments/{abandonedId}/status", token: token);
        Assert.Equal("Processing", localStatus.GetProperty("status").GetString());
        var reconciled = await SendAsync(http, Payment, HttpMethod.Post, "/api/v1/payments", paymentInput, token,
            HttpStatusCode.Accepted, idempotencyKey: "cancelled-payment");
        Assert.Equal(abandonedId, reconciled.GetProperty("id").GetGuid());
        Assert.Equal("Cancelled", reconciled.GetProperty("status").GetString());
        Assert.Equal(before, await OutstandingAsync(http, token));

        var attempts = await Task.WhenAll(
            SendAsync(http, Payment, HttpMethod.Post, "/api/v1/payments", paymentInput, token, HttpStatusCode.Accepted, idempotencyKey: "payment-one"),
            SendAsync(http, Payment, HttpMethod.Post, "/api/v1/payments", paymentInput, token, HttpStatusCode.Accepted, idempotencyKey: "payment-one"));
        var paymentId = attempts[0].GetProperty("id").GetGuid();
        Assert.Equal(paymentId, attempts[1].GetProperty("id").GetGuid());
        Assert.Equal("Processing", attempts[0].GetProperty("status").GetString());
        await SendAsync(http, Payment, HttpMethod.Post, "/api/v1/payments", paymentInput, token, HttpStatusCode.Conflict, idempotencyKey: "payment-two");
        await SendAsync(http, Payment, HttpMethod.Post, "/api/v1/payments/webhooks/mock-gateway", new { paymentId }, expected: HttpStatusCode.Unauthorized);
        await SendAsync(http, Gateway, HttpMethod.Post, $"/api/v1/gateway/payments/{paymentId}/simulate",
            new { outcome = "Succeeded", duplicate = true }, useInternal: true);
        var paid = await SendAsync(http, Payment, HttpMethod.Get, $"/api/v1/payments/{paymentId}/status", token: token);
        Assert.Equal("Succeeded", paid.GetProperty("status").GetString());
        await SendAsync(http, Payment, HttpMethod.Post, "/api/v1/payments", paymentInput, token, HttpStatusCode.Conflict, idempotencyKey: "while-unapplied");
        Assert.Equal(before, await OutstandingAsync(http, token));

        var completion = (await OutboxAsync(http, Payment)).Single(x => x.MessageType == MessageTypes.PaymentCompleted);
        var details = completion.Payload.Deserialize<PaymentCompleted>()!;
        var wrongAmount = MessageEnvelope.Create(MessageTypes.PaymentCompleted, completion.CorrelationId,
            details with { Amount = details.Amount + 1 });
        await SendAsync(http, Core, HttpMethod.Post, Dev + "/apply-payment", wrongAmount,
            expected: HttpStatusCode.Conflict, useInternal: true);
        var applied = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ =>
            SendAsync(http, Core, HttpMethod.Post, Dev + "/apply-payment", completion, useInternal: true)));
        Assert.Single(applied, x => x.GetProperty("applied").GetBoolean());
        var replay = await SendAsync(http, Core, HttpMethod.Post, Dev + "/apply-payment",
            completion with { MessageId = Guid.NewGuid() }, useInternal: true);
        Assert.False(replay.GetProperty("applied").GetBoolean());
        Assert.Equal(before - 1140m, await OutstandingAsync(http, token));

        var queued = await SendAsync(http, Notifications, HttpMethod.Post, Dev + "/messages", completion, useInternal: true);
        Assert.True(queued.GetProperty("queued").GetBoolean());
        var duplicateNotice = await SendAsync(http, Notifications, HttpMethod.Post, Dev + "/messages", completion, useInternal: true);
        Assert.False(duplicateNotice.GetProperty("queued").GetBoolean());
        await WaitUntilAsync(async () => (await SendAsync(http, Notifications, HttpMethod.Get,
            $"/api/v1/notifications/{completion.MessageId}", token: token)).GetProperty("status").GetString() == "Sent");
        await SendAsync(http, Notifications, HttpMethod.Patch, $"/api/v1/notifications/{completion.MessageId}/read", token: token, expected: HttpStatusCode.NoContent);
        await SendAsync(http, Notifications, HttpMethod.Get, $"/api/v1/notifications/{completion.MessageId}", token: secondToken, expected: HttpStatusCode.NotFound);
        var history = await SendAsync(http, Notifications, HttpMethod.Get, "/api/v1/notifications", token: token);
        Assert.Single(history.GetProperty("items").EnumerateArray());
    }

    [BackendFact]
    public async Task FailedNotificationIsRetriedAndStopsAtConfiguredLimit()
    {
        using var http = new HttpClient();
        var envelope = MessageEnvelope.Create(MessageTypes.BillGenerated, Guid.NewGuid().ToString(),
            new CustomerEvent(DemoData.CustomerTwo, "retry-test"));
        await SendAsync(http, Notifications, HttpMethod.Post, Dev + "/messages", envelope, useInternal: true);
        await using var db = new NpgsqlConnection(Environment.GetEnvironmentVariable("SRICARE_TEST_NOTIFICATION_DB"));
        await db.OpenAsync();
        await WaitUntilAsync(async () =>
        {
            await using var read = new NpgsqlCommand("""SELECT "Status" FROM notifications WHERE "Id" = @id""", db);
            read.Parameters.AddWithValue("id", envelope.MessageId);
            return (int?)await read.ExecuteScalarAsync() == 3;
        });
        await using var count = new NpgsqlCommand("""SELECT count(*) FROM notification_attempts WHERE "NotificationId" = @id AND "Status" = 3""", db);
        count.Parameters.AddWithValue("id", envelope.MessageId);
        Assert.Equal(2L, (long)(await count.ExecuteScalarAsync())!);
    }

    private static async Task<decimal> OutstandingAsync(HttpClient http, string token) =>
        (await SendAsync(http, Core, HttpMethod.Get, "/api/v1/bills/outstanding", token: token)).GetProperty("amount").GetDecimal();

    private static async Task<Guid> RequestOtpAsync(HttpClient http, string mobile) =>
        (await SendAsync(http, Identity, HttpMethod.Post, Auth + "/register/request-otp", new { mobileNumber = mobile },
            expected: HttpStatusCode.Accepted)).GetProperty("challengeId").GetGuid();

    private static Task<JsonElement> LoginAsync(HttpClient http, string userName, string password) =>
        SendAsync(http, Identity, HttpMethod.Post, Auth + "/login", new { userName, password });

    private static async Task<MessageEnvelope[]> OutboxAsync(HttpClient http, string service) =>
        (await SendAsync(http, service, HttpMethod.Get, Dev + "/outbox?limit=100", useInternal: true)).Deserialize<MessageEnvelope[]>(Json)!;

    private static async Task<string> ReadSecretAsync(HttpClient http, string type, string recipient)
    {
        var command = (await OutboxAsync(http, Identity)).Last(x => x.MessageType == type &&
            x.Payload.GetProperty("Recipient").GetString() == recipient);
        await SendAsync(http, Notifications, HttpMethod.Post, Dev + "/messages", command, useInternal: true);
        string? secret = null;
        await WaitUntilAsync(async () =>
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, Url(Notifications, $"{Dev}/inbox/{command.MessageId}/take"));
            request.Headers.Add("X-Internal-Key", InternalKey(Notifications));
            using var result = await http.SendAsync(request);
            if (result.StatusCode == HttpStatusCode.NotFound) return false;
            result.EnsureSuccessStatusCode();
            secret = (await result.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("secret").GetString();
            return secret is not null;
        });
        return secret!;
    }

    private static Task ExpireChallengeAsync(Guid challenge) => UpdateChallengeAsync(challenge,
        """UPDATE "Otps" SET "ExpiresAt" = NOW() - INTERVAL '1 minute' WHERE "Id" = @id""");
    private static Task ResetChallengeCooldownAsync(Guid challenge) => UpdateChallengeAsync(challenge,
        """UPDATE "Otps" SET "CreatedAt" = NOW() - INTERVAL '5 minutes' WHERE "Id" = @id""");

    private static async Task UpdateChallengeAsync(Guid challenge, string sql)
    {
        await using var db = new NpgsqlConnection(Environment.GetEnvironmentVariable("SRICARE_TEST_IDENTITY_DB"));
        await db.OpenAsync();
        await using var command = new NpgsqlCommand(sql, db);
        command.Parameters.AddWithValue("id", challenge);
        Assert.Equal(1, await command.ExecuteNonQueryAsync());
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> predicate)
    {
        for (var i = 0; i < 60; i++)
        {
            if (await predicate()) return;
            await Task.Delay(200);
        }
        Assert.Fail("Timed out waiting for notification delivery.");
    }

    private static async Task<JsonElement> SendAsync(HttpClient http, string service, HttpMethod method, string path,
        object? body = null, string? token = null, HttpStatusCode expected = HttpStatusCode.OK, bool useInternal = false,
        string? idempotencyKey = null)
    {
        using var request = new HttpRequestMessage(method, Url(service, path));
        if (body is not null) request.Content = JsonContent.Create(body);
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (useInternal) request.Headers.Add("X-Internal-Key", InternalKey(service));
        if (idempotencyKey is not null) request.Headers.Add("Idempotency-Key", idempotencyKey);
        using var response = await http.SendAsync(request);
        Assert.True(response.StatusCode == expected, $"{method} {service}{path} expected {(int)expected}, got {(int)response.StatusCode}.");
        if (response.Content.Headers.ContentType?.MediaType != "application/json") return default;
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static string InternalKey(string service) =>
        Environment.GetEnvironmentVariable($"SRICARE_TEST_{service.ToUpperInvariant()}_KEY")
        ?? Environment.GetEnvironmentVariable("SRICARE_TEST_INTERNAL")
        ?? throw new InvalidOperationException($"Configure the test key for {service}.");

    private static string Url(string service, string path)
    {
        var port = service switch
        {
            Identity => 1, Customer => 2, Core => 3, Payment => 4, Notifications => 5, "provisioning" => 6, Gateway => 7,
            _ => throw new ArgumentOutOfRangeException(nameof(service))
        };
        return $"{Root}{port}{path}";
    }
}

