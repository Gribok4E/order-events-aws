using System.ComponentModel.DataAnnotations;

namespace Orders.Api.Infrastructure;

/// <summary>Names of the AWS resources the API uses.</summary>
public sealed class OrdersOptions
{
    public const string SectionName = "Orders";

    [Required]
    [RegularExpression("^[A-Za-z0-9_.-]{3,255}$")]
    public string TableName { get; set; } = "";

    [Required]
    [RegularExpression(@"^arn:aws[a-z-]*:sns:[a-z0-9-]+:\d{12}:[A-Za-z0-9_-]{1,256}$")]
    public string TopicArn { get; set; } = "";
}
