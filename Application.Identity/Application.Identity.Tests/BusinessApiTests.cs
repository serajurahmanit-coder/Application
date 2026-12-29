using System.Net;
using System.Net.Http.Json;
using Application.Core.Models.Business;
using Microsoft.Data.SqlClient;

namespace Application.Identity.Tests;

public sealed partial class BillingTests
{
    private async Task ApplyBusinessMigration()
    {
        var sql = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Database", "012_BusinessModules.sql"));
        await using var connection = new SqlConnection(database.ConnectionString); await connection.OpenAsync();
        using var command = new SqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
        await command.ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task CustomerAndTicketAccessEnforcesOwnershipAndPreventsHistoryTransfer()
    {
        await ApplyBusinessMigration();
        var clock = new Clock(); using var factory = new Factory(database.ConnectionString, clock);
        using var manager = factory.Client(); using var first = factory.Client(); using var second = factory.Client(); using var support = factory.Client(); using var admin = factory.Client();
        var managerUser = await database.CreateUserAsync(roleName: "Manager");
        var firstUser = await database.CreateUserAsync(); var secondUser = await database.CreateUserAsync();
        var supportUser = await database.CreateUserAsync(roleName: "Support"); var adminUser = await database.CreateUserAsync(roleName: "Admin");
        await Login(manager, managerUser); await Login(first, firstUser); await Login(second, secondUser); await Login(support, supportUser); await Login(admin, adminUser);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync("/api/customers")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await first.GetAsync("/api/customers")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.GetAsync("/api/customers")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await manager.GetAsync("/api/tickets")).StatusCode);
        var created = await manager.PostAsJsonAsync("/api/customers", new { name = "First customer", contact = "first@example.test", userId = firstUser.Id });
        Assert.Equal(HttpStatusCode.OK, created.StatusCode); var customer = (await created.Content.ReadFromJsonAsync<Customer>())!;
        Assert.Equal(firstUser.Id, customer.UserId);
        Assert.Equal(HttpStatusCode.Conflict, (await manager.PostAsJsonAsync("/api/customers", new { name = "Duplicate", contact = "x", userId = firstUser.Id })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await manager.PostAsJsonAsync("/api/customers", new { name = "Missing", contact = "x", userId = Guid.NewGuid() })).StatusCode);
        Assert.Equal(customer.Id, (await manager.GetFromJsonAsync<Customer>($"/api/customers/{customer.Id}"))!.Id);
        var updated = await manager.PutAsJsonAsync($"/api/customers/{customer.Id}", new { name = "Updated", contact = "updated@example.test", userId = firstUser.Id });
        Assert.Equal("Updated", (await updated.Content.ReadFromJsonAsync<Customer>())!.Name);
        var transientResponse = await manager.PostAsJsonAsync("/api/customers", new { name = "Transient", contact = "x", userId = secondUser.Id });
        var transient = (await transientResponse.Content.ReadFromJsonAsync<Customer>())!;
        Assert.Equal(HttpStatusCode.NoContent, (await manager.DeleteAsync($"/api/customers/{transient.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await manager.GetAsync($"/api/customers/{transient.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await second.PostAsJsonAsync("/api/tickets", new { subject = "Unlinked", description = "Cannot create" })).StatusCode);
        var ticketResponse = await first.PostAsJsonAsync("/api/tickets", new { subject = "Help", description = "A problem", customerId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.OK, ticketResponse.StatusCode); var ticket = (await ticketResponse.Content.ReadFromJsonAsync<Ticket>())!;
        Assert.Equal(customer.Id, ticket.CustomerId); Assert.Equal("Open", ticket.Status);
        Assert.Empty((await second.GetFromJsonAsync<Ticket[]>("/api/tickets"))!);
        Assert.Contains((await support.GetFromJsonAsync<Ticket[]>("/api/tickets"))!, t => t.Id == ticket.Id);
        Assert.Equal(HttpStatusCode.Forbidden, (await first.PutAsJsonAsync($"/api/tickets/{ticket.Id}", new { status = "Resolved", resolution = "Done" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await support.PutAsJsonAsync($"/api/tickets/{ticket.Id}", new { status = "Resolved", resolution = " " })).StatusCode);
        var progress = await support.PutAsJsonAsync($"/api/tickets/{ticket.Id}", new { status = "InProgress", resolution = "ignored" });
        Assert.Equal("InProgress", (await progress.Content.ReadFromJsonAsync<Ticket>())!.Status);
        Assert.Equal(HttpStatusCode.OK, (await support.PutAsJsonAsync($"/api/tickets/{ticket.Id}", new { status = "Resolved", resolution = "Done" })).StatusCode);
        var reopened = await support.PutAsJsonAsync($"/api/tickets/{ticket.Id}", new { status = "Open", resolution = "ignored" });
        Assert.Null((await reopened.Content.ReadFromJsonAsync<Ticket>())!.Resolution);
        Assert.Equal(HttpStatusCode.Conflict, (await manager.PutAsJsonAsync($"/api/customers/{customer.Id}", new { name = customer.Name, contact = customer.Contact, userId = secondUser.Id })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await manager.DeleteAsync($"/api/customers/{customer.Id}")).StatusCode);
        var superUser = await database.CreateUserAsync(roleName: "Super Admin"); await Login(admin, superUser);
        var createdBySuper = await admin.PostAsJsonAsync("/api/tickets", new { subject = "Admin help", description = "For customer", customerId = customer.Id });
        Assert.Equal(customer.Id, (await createdBySuper.Content.ReadFromJsonAsync<Ticket>())!.CustomerId);
    }

    [Fact]
    public async Task AccountantCanReadReportsButCannotManageBilling()
    {
        await ApplyBusinessMigration();
        var clock = new Clock(); using var factory = new Factory(database.ConnectionString, clock); using var client = factory.Client();
        var accountant = await database.CreateUserAsync(roleName: "Accountant"); await Login(client, accountant);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/payments")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/reports/subscriptions")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/admin/billing/subscriptions")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/tickets")).StatusCode);
    }

    [Fact]
    public async Task CheckoutFailsClosedWithoutChargingOrChangingAccount()
    {
        var clock = new Clock(); using var factory = new Factory(database.ConnectionString, clock); using var client = factory.Client();
        var user = await database.CreateUserAsync(); await Login(client, user);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.PostAsJsonAsync("/api/billing/checkout/orders", new { quoteId = Guid.NewGuid() })).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.PostAsJsonAsync("/api/billing/checkout/verify", new { orderId = "order_fake", paymentId = "pay_fake", signature = "fake" })).StatusCode);
        Assert.Equal("Free", (await client.GetFromJsonAsync<Application.Core.Models.Billing.BillingAccount>("/api/billing/me"))!.Status);
    }
}
