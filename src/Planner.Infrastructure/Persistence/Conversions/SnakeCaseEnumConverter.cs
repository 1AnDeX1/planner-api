using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Planner.Infrastructure.Persistence.Conversions;

/// <summary>Stores an enum as its <c>snake_case</c> name (text column with a CHECK constraint, see <see cref="EnumColumns"/>).</summary>
public sealed class SnakeCaseEnumConverter<TEnum>
    : ValueConverter<TEnum, string>
    where TEnum : struct, Enum
{
    public SnakeCaseEnumConverter()
        : base(value => DatabaseEnums.ToDatabase(value),
        text => DatabaseEnums.FromDatabase<TEnum>(text))
    {
    }
}

public static class EnumColumns
{
    /// <summary>Maps the property to a <c>text</c> column holding the snake_case enum name.</summary>
    public static PropertyBuilder<TEnum> HasSnakeCaseEnum<TEnum>(this PropertyBuilder<TEnum> property)
        where TEnum : struct, Enum
        => property.HasConversion(new SnakeCaseEnumConverter<TEnum>()).HasColumnType("text");

    /// <summary>The CHECK constraint expression generated from the enum, for example <c>role IN ('developer', 'team_lead')</c>.</summary>
    public static string CheckSql<TEnum>(string column)
        where TEnum : struct, Enum
        => $"{column} IN ({string.Join(", ", DatabaseEnums.Values<TEnum>().Select(value => $"'{value}'"))})";

    /// <summary>Constraint name: <c>ck_&lt;table&gt;_&lt;column&gt;</c>.</summary>
    public static string CheckName(string table, string column) => $"ck_{table}_{column}";
}
