using System.Data;
using System.Text;
using ExcelDataReader;
using Microsoft.Data.SqlClient;
using Samesum.Core.Reports;

namespace Samesum.Core.Data;

public static class DataSources
{
    static DataSources() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    /// <summary>The first sheet of a workbook, or a CSV file, whose first row names its columns.</summary>
    public static DataTable FromFile(string fileName, byte[] bytes)
    {
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            using var reader = fileName.EndsWith(".csv", StringComparison.OrdinalIgnoreCase)
                ? ExcelReaderFactory.CreateCsvReader(stream)
                : ExcelReaderFactory.CreateReader(stream);
            var set = reader.AsDataSet(new ExcelDataSetConfiguration
            {
                ConfigureDataTable = _ => new ExcelDataTableConfiguration { UseHeaderRow = true },
            });
            return set.Tables.Count > 0 ? set.Tables[0] : throw new ReportException($"“{fileName}” has no rows.");
        }
        catch (Exception e) when (e is not (ReportException or OutOfMemoryException))
        {
            throw new ReportException($"“{fileName}” could not be read as CSV or Excel: {e.Message}");
        }
    }

    /// <summary>
    /// Runs one query. It is the person's own, on their own server, and what it changes is rolled
    /// back; a login that can only read is still the right one to give.
    /// </summary>
    public static async Task<DataTable> FromSqlServerAsync(string connectionString, string sql,
        IReadOnlyDictionary<string, object?> parameters, CancellationToken cancel)
    {
        try
        {
            await using var connection = new SqlConnection(connectionString);
            await connection.OpenAsync(cancel);
            await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(cancel);
            await using var command = new SqlCommand(sql, connection, transaction) { CommandTimeout = 120 };
            foreach (var (name, value) in parameters)
                command.Parameters.AddWithValue("@" + new string(name.Where(c => char.IsLetterOrDigit(c) || c == '_').ToArray()), value ?? DBNull.Value);
            var table = new DataTable();
            await using (var reader = await command.ExecuteReaderAsync(cancel)) table.Load(reader);
            await transaction.RollbackAsync(cancel);
            return table;
        }
        catch (Exception e) when (e is SqlException or ArgumentException or InvalidOperationException or ConstraintException)
        {
            throw new ReportException("SQL Server: " + e.Message);
        }
    }
}
