using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace Contract.Api.Controllers;

internal static class OpenCaseValidation
{
    public const string Title = "Thông tin hồ sơ chưa hợp lệ.";
    public const string ContractId = "Mã hợp đồng không hợp lệ.";
    public const string Kind = "Loại yêu cầu phải là tranh chấp hoặc hủy hợp đồng.";
    public const string MilestoneId = "Mã milestone không hợp lệ.";

    public static void Configure(ApiBehaviorOptions options)
    {
        var defaultResponse = options.InvalidModelStateResponseFactory;
        options.InvalidModelStateResponseFactory = context =>
            context.ActionDescriptor is ControllerActionDescriptor
            {
                ControllerTypeInfo: var controller,
                ActionName: nameof(DisputesController.Open)
            } && controller.AsType() == typeof(DisputesController)
                ? InvalidJson(context) : defaultResponse(context);
    }

    private static IActionResult InvalidJson(ActionContext context)
    {
        var errors = new ModelStateDictionary();
        foreach (var (key, entry) in context.ModelState)
        {
            if (entry.Errors.Count == 0) continue;
            var field = key.TrimStart('$', '.').Split('.', '[')[0].ToLowerInvariant();
            var (name, message) = field switch
            {
                "contractid" => ("contractId", ContractId),
                "kind" => ("kind", Kind),
                "milestoneid" => ("milestoneId", MilestoneId),
                "category" => ("category", "Nhóm vấn đề phải là văn bản."),
                "reason" => ("reason", "Lý do phải là văn bản."),
                "description" => ("description", "Mô tả phải là văn bản."),
                "evidenceurl" => ("evidenceUrl", "Đường dẫn bằng chứng phải là văn bản."),
                "plan" => ("plan", "Phương án hủy hợp đồng không hợp lệ."),
                "unilateral" => ("unilateral", "Giá trị hủy đơn phương không hợp lệ."),
                _ => ("", "")
            };
            if (name.Length > 0) errors.AddModelError(name, message);
        }
        if (errors.ErrorCount == 0)
            errors.AddModelError("", "Không đọc được dữ liệu hồ sơ. Vui lòng kiểm tra biểu mẫu.");

        var factory = context.HttpContext.RequestServices.GetRequiredService<ProblemDetailsFactory>();
        return new BadRequestObjectResult(factory.CreateValidationProblemDetails(context.HttpContext, errors, title: Title))
        {
            ContentTypes = { "application/problem+json" }
        };
    }
}
