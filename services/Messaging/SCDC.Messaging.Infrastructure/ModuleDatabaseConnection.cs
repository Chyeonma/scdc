using Microsoft.Extensions.Configuration;
using Npgsql;

namespace SCDC.Messaging.Infrastructure;

public static class ModuleDatabaseConnection
{
    public static string Get(IConfiguration configuration, string module)
    {
        var value=configuration.GetConnectionString(module);
        if(string.IsNullOrWhiteSpace(value))
            throw new InvalidOperationException($"ConnectionStrings:{module} must be configured.");
        var connection=new NpgsqlConnectionStringBuilder(value);
        var passwordFile = configuration["ConnectionStrings:" + module + "PasswordFile"];
        if (!string.IsNullOrWhiteSpace(passwordFile))
        {
            if (!string.IsNullOrEmpty(connection.Password))
                throw new InvalidOperationException("Configure either a database password file or an inline password.");
            connection.Password = File.ReadAllText(passwordFile).TrimEnd('\r', '\n');
            if (string.IsNullOrEmpty(connection.Password)) throw new InvalidOperationException("Database password file must not be empty.");
        }
        // Three independent pools share PostgreSQL's default 100 connections.
        // An explicit connection-string limit can override the local default.
        if(!connection.ShouldSerialize("Maximum Pool Size")) connection.MaxPoolSize=20;
        return connection.ConnectionString;
    }
}
