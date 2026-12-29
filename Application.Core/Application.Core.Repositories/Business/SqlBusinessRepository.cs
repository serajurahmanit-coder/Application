using Application.Core.Models.Billing;
using Application.Core.Models.Business;
using Microsoft.Data.SqlClient;

namespace Application.Core.Repositories.Business;

public sealed class SqlBusinessRepository(ICoreSqlConnectionFactory connections, TimeProvider clock) : IBusinessRepository
{
    private static SqlCommand Command(SqlConnection c, string sql, params (string, object?)[] args)
    {
        var cmd = new SqlCommand(sql, c);
        foreach (var (key, value) in args) cmd.Parameters.AddWithValue(key, value ?? DBNull.Value);
        return cmd;
    }
    private async Task<SqlConnection> Open(CancellationToken ct)
    {
        var c = connections.Create();
        try { await c.OpenAsync(ct); return c; } catch { await c.DisposeAsync(); throw; }
    }
    private static Customer ReadCustomer(SqlDataReader r) => new(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetGuid(3));
    private static Ticket ReadTicket(SqlDataReader r) => new(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetString(3), r.GetString(4), r.IsDBNull(5) ? null : r.GetString(5), r.GetFieldValue<DateTimeOffset>(6));
    public async Task<Customer[]> Customers(CancellationToken ct)
    {
        await using var c = await Open(ct); using var cmd = Command(c, "SELECT Id,Name,Contact,UserId FROM dbo.Customers ORDER BY Name,Id");
        await using var r = await cmd.ExecuteReaderAsync(ct); var result = new List<Customer>();
        while (await r.ReadAsync(ct)) result.Add(ReadCustomer(r)); return result.ToArray();
    }
    public async Task<Customer?> Customer(Guid id, CancellationToken ct)
    {
        await using var c = await Open(ct); using var cmd = Command(c, "SELECT Id,Name,Contact,UserId FROM dbo.Customers WHERE Id=@Id", ("@Id", id));
        await using var r = await cmd.ExecuteReaderAsync(ct); return await r.ReadAsync(ct) ? ReadCustomer(r) : null;
    }
    public async Task<Customer> SaveCustomer(Guid? id, CustomerRequest request, CancellationToken ct)
    {
        var customer = new Customer(id ?? Guid.NewGuid(), request.Name.Trim(), request.Contact.Trim(), request.UserId);
        await using var c = await Open(ct);
        using var cmd = Command(c, id is null ? "INSERT dbo.Customers(Id,Name,Contact,UserId) VALUES(@Id,@Name,@Contact,@UserId)" : """
            SET XACT_ABORT ON; BEGIN TRANSACTION;
            DECLARE @OldUser uniqueidentifier;
            SELECT @OldUser=UserId FROM dbo.Customers WITH(UPDLOCK,HOLDLOCK) WHERE Id=@Id;
            IF @OldUser IS NULL THROW 50101, 'Customer not found', 1;
            IF @OldUser<>@UserId AND EXISTS(SELECT 1 FROM dbo.Tickets WITH(UPDLOCK,HOLDLOCK) WHERE CustomerId=@Id)
                THROW 50102, 'Cannot transfer ticket history', 1;
            UPDATE dbo.Customers SET Name=@Name,Contact=@Contact,UserId=@UserId WHERE Id=@Id;
            COMMIT TRANSACTION;
            """, ("@Id", customer.Id), ("@Name", customer.Name), ("@Contact", customer.Contact), ("@UserId", customer.UserId));
        try { if (await cmd.ExecuteNonQueryAsync(ct) == 0) throw new BillingException(404, "Customer not found."); }
        catch (SqlException e) when (e.Number is 2601 or 2627) { throw new BillingException(409, "This Identity user is already linked to a customer."); }
        catch (SqlException e) when (e.Number == 50101) { throw new BillingException(404, "Customer not found."); }
        catch (SqlException e) when (e.Number == 50102) { throw new BillingException(409, "A customer with tickets cannot be transferred to another user."); }
        catch (SqlException e) when (e.Number == 547) { throw new BillingException(400, "The linked Identity user does not exist."); }
        return customer;
    }
    public async Task DeleteCustomer(Guid id, CancellationToken ct)
    {
        await using var c = await Open(ct); using var cmd = Command(c, "DELETE dbo.Customers WHERE Id=@Id", ("@Id", id));
        try { if (await cmd.ExecuteNonQueryAsync(ct) == 0) throw new BillingException(404, "Customer not found."); }
        catch (SqlException e) when (e.Number == 547) { throw new BillingException(409, "Customers with tickets cannot be deleted."); }
    }
    public async Task<Ticket[]> Tickets(Guid? owner, CancellationToken ct)
    {
        await using var c = await Open(ct); using var cmd = Command(c, "SELECT t.Id,t.CustomerId,t.Subject,t.Description,t.Status,t.Resolution,t.CreatedAt FROM dbo.Tickets t JOIN dbo.Customers c ON c.Id=t.CustomerId WHERE @Owner IS NULL OR c.UserId=@Owner ORDER BY t.CreatedAt DESC,t.Id", ("@Owner", owner));
        await using var r = await cmd.ExecuteReaderAsync(ct); var result = new List<Ticket>(); while (await r.ReadAsync(ct)) result.Add(ReadTicket(r)); return result.ToArray();
    }
    public async Task<Ticket> CreateTicket(Guid owner, CreateTicketRequest request, CancellationToken ct)
    {
        await using var c = await Open(ct); var id = Guid.NewGuid();
        using var cmd = Command(c, "INSERT dbo.Tickets(Id,CustomerId,Subject,Description,Status,CreatedAt) OUTPUT inserted.Id,inserted.CustomerId,inserted.Subject,inserted.Description,inserted.Status,inserted.Resolution,inserted.CreatedAt SELECT @Id,Id,@Subject,@Description,'Open',@Now FROM dbo.Customers WHERE (@CustomerId IS NOT NULL AND Id=@CustomerId) OR (@CustomerId IS NULL AND UserId=@Owner)", ("@Id", id), ("@Owner", owner), ("@CustomerId", request.CustomerId), ("@Subject", request.Subject.Trim()), ("@Description", request.Description.Trim()), ("@Now", clock.GetUtcNow()));
        await using var r = await cmd.ExecuteReaderAsync(ct); if (!await r.ReadAsync(ct)) throw new BillingException(409, "The selected or linked customer was not found."); return ReadTicket(r);
    }
    public async Task<Ticket> ResolveTicket(Guid id, UpdateTicketRequest request, CancellationToken ct)
    {
        await using var c = await Open(ct); using var cmd = Command(c, "UPDATE dbo.Tickets SET Status=@Status,Resolution=@Resolution OUTPUT inserted.Id,inserted.CustomerId,inserted.Subject,inserted.Description,inserted.Status,inserted.Resolution,inserted.CreatedAt WHERE Id=@Id", ("@Id", id), ("@Status", request.Status), ("@Resolution", request.Resolution));
        await using var r = await cmd.ExecuteReaderAsync(ct); if (!await r.ReadAsync(ct)) throw new BillingException(404, "Ticket not found."); return ReadTicket(r);
    }
    public async Task<Payment[]> Payments(CancellationToken ct)
    {
        await using var c = await Open(ct); using var cmd = Command(c, "SELECT Id,UserId,OrderId,PaymentId,Amount,Currency,Status,CreatedAt FROM billing.Payments ORDER BY CreatedAt DESC,Id");
        await using var r = await cmd.ExecuteReaderAsync(ct); var result = new List<Payment>();
        while (await r.ReadAsync(ct)) result.Add(new(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3), r.GetDecimal(4), r.GetString(5), r.GetString(6), r.GetFieldValue<DateTimeOffset>(7))); return result.ToArray();
    }
}
