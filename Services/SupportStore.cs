using Backend.Models;
using Npgsql;

namespace Backend.Services;

// Thrown when the database refuses because the project is over its monthly limit.
public class DatabaseRestingException : Exception
{
    public DatabaseRestingException(Exception inner) : base("Database resting", inner) { }
}

public class SupportStore
{
    private const string CreateTablesSql = """
        CREATE TABLE IF NOT EXISTS public.support_customers (
            id integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
            name text NOT NULL,
            product text NOT NULL,
            region text NOT NULL,
            contact_email text NOT NULL,
            notes text NOT NULL DEFAULT ''
        );
        CREATE TABLE IF NOT EXISTS public.support_tickets (
            id integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
            title text NOT NULL,
            product text NOT NULL,
            status text NOT NULL,
            priority text NOT NULL,
            customer_name text NOT NULL,
            summary text NOT NULL DEFAULT '',
            escalated_to text NOT NULL DEFAULT ''
        );
        """;

    private const string SeedSql = """
        INSERT INTO public.support_customers (name, product, region, contact_email, notes) VALUES
            ('Northwind Logistics', 'Content Hub', 'EMEA', 'it@northwind-logistics.example', 'Uses Content Hub for contracts. Renewal in March.'),
            ('Bluebird Insurance', 'Doc Capture', 'North America', 'ops@bluebird.example', 'Scans about 40,000 claim forms a month.'),
            ('Harbor Health Group', 'Workflow Studio', 'APAC', 'support@harborhealth.example', 'Asked for faster approval routing.'),
            ('Kestrel Retail', 'Content Hub', 'North America', 'helpdesk@kestrel.example', 'Multi-country rollout in progress.');
        INSERT INTO public.support_tickets (title, product, status, priority, customer_name, summary, escalated_to) VALUES
            ('Search index not returning recent documents', 'Content Hub', 'Escalated', 'High', 'Northwind Logistics', 'New documents are missing from search for about two hours after upload.', 'Engineering - Indexing'),
            ('Scanner batch stops at page 200', 'Doc Capture', 'Open', 'Medium', 'Bluebird Insurance', 'Batch import halts silently on large PDFs.', ''),
            ('Approval step skipped after timeout', 'Workflow Studio', 'Escalated', 'Critical', 'Harbor Health Group', 'Documents bypass the manager approval when the timer expires.', 'Product - Workflows'),
            ('Login loop behind proxy', 'Content Hub', 'Waiting on customer', 'Low', 'Kestrel Retail', 'Users are redirected in a loop after SSO sign-in.', ''),
            ('Export to CSV drops columns', 'Doc Capture', 'Open', 'Medium', 'Kestrel Retail', 'Custom fields are missing from the export file.', '');
        """;

    // One query over both tables. A match is a word found in the name, product or region of a customer,
    // or in the title, product or summary of a ticket.
    private const string SearchSql = """
        SELECT 'customer' AS kind, id, name AS title, product || ' · ' || region AS subtitle
        FROM public.support_customers
        WHERE name ILIKE @pattern OR product ILIKE @pattern OR region ILIKE @pattern
        UNION ALL
        SELECT 'ticket', id, title, product || ' · ' || status
        FROM public.support_tickets
        WHERE title ILIKE @pattern OR product ILIKE @pattern OR summary ILIKE @pattern
        LIMIT 50;
        """;

    private readonly NpgsqlDataSource _dataSource;
    private readonly SemaphoreSlim _schemaLock = new(1, 1);
    private bool _schemaReady;

    public SupportStore(IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("DefaultConnection")
            ?? throw new InvalidOperationException("Database connection string not found");
        _dataSource = NpgsqlDataSource.Create(connectionString);
    }

    public async Task<List<SearchHit>> SearchAsync(string query)
    {
        await EnsureSchemaAsync();
        var pattern = "%" + EscapeLike(query) + "%";
        return await RunAsync(async connection =>
        {
            await using var command = new NpgsqlCommand(SearchSql, connection);
            command.Parameters.AddWithValue("pattern", pattern);
            await using var reader = await command.ExecuteReaderAsync();
            var hits = new List<SearchHit>();
            while (await reader.ReadAsync())
            {
                hits.Add(new SearchHit(reader.GetString(0), reader.GetInt32(1), reader.GetString(2), reader.GetString(3)));
            }
            return hits;
        });
    }

    public async Task<Customer?> GetCustomerAsync(int id)
    {
        await EnsureSchemaAsync();
        return await RunAsync(async connection =>
        {
            await using var command = new NpgsqlCommand(
                "SELECT id, name, product, region, contact_email, notes FROM public.support_customers WHERE id = @id",
                connection);
            command.Parameters.AddWithValue("id", id);
            await using var reader = await command.ExecuteReaderAsync();
            if (!await reader.ReadAsync()) return null;
            return new Customer(reader.GetInt32(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
                reader.GetString(4), reader.GetString(5));
        });
    }

    public async Task<Ticket?> GetTicketAsync(int id)
    {
        await EnsureSchemaAsync();
        return await RunAsync(async connection =>
        {
            await using var command = new NpgsqlCommand(
                "SELECT id, title, product, status, priority, customer_name, summary, escalated_to " +
                "FROM public.support_tickets WHERE id = @id",
                connection);
            command.Parameters.AddWithValue("id", id);
            await using var reader = await command.ExecuteReaderAsync();
            if (!await reader.ReadAsync()) return null;
            return new Ticket(reader.GetInt32(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
                reader.GetString(4), reader.GetString(5), reader.GetString(6), reader.GetString(7));
        });
    }

    // Creates the tables and sample rows the first time a request needs them, then does nothing.
    private async Task EnsureSchemaAsync()
    {
        if (_schemaReady) return;
        await _schemaLock.WaitAsync();
        try
        {
            if (_schemaReady) return;
            await RunAsync(async connection =>
            {
                await using (var create = new NpgsqlCommand(CreateTablesSql, connection))
                {
                    await create.ExecuteNonQueryAsync();
                }
                await using (var count = new NpgsqlCommand(
                    "SELECT (SELECT COUNT(*) FROM public.support_customers) + (SELECT COUNT(*) FROM public.support_tickets)",
                    connection))
                {
                    if (Convert.ToInt64(await count.ExecuteScalarAsync()) == 0)
                    {
                        await using var seed = new NpgsqlCommand(SeedSql, connection);
                        await seed.ExecuteNonQueryAsync();
                    }
                }
                return true;
            });
            _schemaReady = true;
        }
        finally
        {
            _schemaLock.Release();
        }
    }

    private async Task<T> RunAsync<T>(Func<NpgsqlConnection, Task<T>> work)
    {
        try
        {
            await using var connection = await _dataSource.OpenConnectionAsync();
            return await work(connection);
        }
        catch (Exception ex) when (IsQuotaError(ex))
        {
            throw new DatabaseRestingException(ex);
        }
    }

    private static bool IsQuotaError(Exception ex)
    {
        for (var current = ex; current != null; current = current.InnerException)
        {
            if (current.Message.Contains("exceeded", StringComparison.OrdinalIgnoreCase) &&
                current.Message.Contains("quota", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    // Escapes the LIKE wildcards so the user's text is matched as plain text.
    private static string EscapeLike(string text) =>
        text.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
}
