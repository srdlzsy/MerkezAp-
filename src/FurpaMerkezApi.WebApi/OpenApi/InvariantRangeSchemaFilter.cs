using System.ComponentModel.DataAnnotations;
using System.Globalization;
using Microsoft.OpenApi.Models;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace FurpaMerkezApi.WebApi.OpenApi;

public sealed class InvariantRangeSchemaFilter : ISchemaFilter
{
    public void Apply(OpenApiSchema schema, SchemaFilterContext context)
    {
        var range = context.MemberInfo?
            .GetCustomAttributes(typeof(RangeAttribute), inherit: true)
            .OfType<RangeAttribute>()
            .FirstOrDefault();

        if (range?.ParseLimitsInInvariantCulture != true)
        {
            return;
        }

        schema.Minimum = Convert.ToDecimal(range.Minimum, CultureInfo.InvariantCulture);
        schema.Maximum = Convert.ToDecimal(range.Maximum, CultureInfo.InvariantCulture);
    }
}
