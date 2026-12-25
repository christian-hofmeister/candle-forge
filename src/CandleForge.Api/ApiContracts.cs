using Microsoft.OpenApi;

namespace CandleForge.Api;

public static class ApiContracts
{
    public static IServiceCollection AddApiContracts(this IServiceCollection services)
    {
        services.ConfigureHttpJsonOptions(options =>
        {
            options.SerializerOptions.Converters.Add(new DecimalStringConverter());
            options.SerializerOptions.Converters.Add(new UtcTimestampConverter());
            options.SerializerOptions.Converters.Add(new UtcDateTimeConverter());
        });
        services.AddOpenApi(options => options.AddSchemaTransformer((schema, context, cancellationToken) =>
        {
            var type = Nullable.GetUnderlyingType(context.JsonTypeInfo.Type) ?? context.JsonTypeInfo.Type;
            if (type == typeof(decimal) || type == typeof(DateTimeOffset) || type == typeof(DateTime))
            {
                schema.Type = JsonSchemaType.String |
                    (Nullable.GetUnderlyingType(context.JsonTypeInfo.Type) is not null ? JsonSchemaType.Null : 0);
                if (type == typeof(decimal))
                {
                    schema.Format = null;
                    schema.Pattern = DecimalStringConverter.Pattern;
                    schema.Description = "Exact .NET decimal as a string; decimal point, no exponent or grouping; at most 28 fractional digits. Values must be exactly representable within the decimal range. Output omits trailing fractional zeros.";
                }
                else
                {
                    schema.Format = "date-time";
                    schema.Pattern = UtcTimestampConverter.Pattern;
                    schema.Description = "UTC instant. Input requires Z or +00:00 and at most seven fractional digits. Output uses Z and exactly seven fractional digits (100 ns precision).";
                }
            }
            return Task.CompletedTask;
        }));
        return services;
    }
}
