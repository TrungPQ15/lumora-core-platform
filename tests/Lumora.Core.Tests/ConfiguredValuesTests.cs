using FluentValidation;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Configurations;
using Lumora.Core.Application.Errors;
using Lumora.Core.Application.Features.Auth.Services;
using Lumora.Core.Application.Features.Billing.Notifications;
using Lumora.Core.Application.Features.Jobs;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace Lumora.Core.Tests;

/// <summary>
/// No hard-coding (2026-12-07): numbers people read come from configuration, and the server sends them with the data
/// so the web's translated text says what this deployment does.
/// </summary>
public sealed class ConfiguredValuesTests
{
    [Fact]
    public void Job_descriptions_carry_the_configured_days()
    {
        using var provider = new ServiceCollection()
            .Configure<JobOptions>(options => options.HistoryKeepDays = 30)
            .Configure<BillingReminderOptions>(options => options.ReminderDays = 5)
            .AddCoreJobs()
            .BuildServiceProvider();
        var catalog = new JobCatalog(provider.GetServices<JobRegistration>(), provider);

        Assert.Equal("30", catalog.DescriptionValues(CoreJobs.PurgeJobHistory.Key)["days"]);
        Assert.Equal("5", catalog.DescriptionValues(BillingRemindersJob.Definition.Key)["days"]);
        Assert.Empty(catalog.DescriptionValues(CoreJobs.ExpireActionProposals.Key));
    }

    [Fact]
    public void Out_of_range_settings_are_kept_within_their_limits()
    {
        Assert.Equal(7, new JobOptions { HistoryKeepDays = 1 }.KeepDays);
        Assert.Equal(30, new BillingReminderOptions { ReminderDays = 400 }.Days);
        var sessions = new DeviceSessionService(null!, null!, null!, Options.Create(new JwtOptions()), TimeProvider.System,
            Options.Create(new DeviceTrustOptions { IdleDays = 0 }));
        Assert.Equal(1, sessions.TrustedIdleDays);
    }

    [Fact]
    public void Errors_carry_the_values_their_message_mentions()
    {
        var error = new AppError("SAMPLE_TOO_MANY", "At most 20.", ErrorType.Validation).WithValues(("max", 20));

        Assert.Equal("20", error.Values!["max"]);
        Assert.Null(new AppError("SAMPLE", "Plain.", ErrorType.Validation).Values);
    }

    [Fact]
    public void Counted_job_results_keep_the_kind_and_count()
    {
        var some = CoreJobs.Counted(JobOutputs.Sent, 4);
        var none = CoreJobs.Counted(JobOutputs.Sent, 0);

        Assert.Equal(("Sent 4", JobOutputs.Sent, (int?)4), (some.Output, some.OutputKind, some.OutputCount));
        Assert.Equal(("Nothing to do", JobOutputs.Nothing, (int?)null), (none.Output, none.OutputKind, none.OutputCount));
    }

    private sealed record SampleRequest(string Name);

    private sealed class SampleValidator : AbstractValidator<SampleRequest>
    {
        public SampleValidator() => RuleFor(request => request.Name).MaximumLength(3)
            .WithMessage("At most 3.").WithErrorCode("SAMPLE_NAME_TOO_LONG").WithValues(("max", 3));
    }

    private sealed class PlainValidator : AbstractValidator<SampleRequest>
    {
        public PlainValidator() => RuleFor(request => request.Name).MaximumLength(3);
    }

    [Fact]
    public void Validation_failures_keep_the_rule_code_and_values()
    {
        var coded = ValidationErrors.From(new SampleValidator().Validate(new SampleRequest("long name")));
        Assert.Equal(("SAMPLE_NAME_TOO_LONG", "At most 3.", "3"), (coded.Code, coded.Message, coded.Values!["max"]));

        var plain = ValidationErrors.From(new PlainValidator().Validate(new SampleRequest("long name")));
        Assert.Equal(ErrorCode.VALIDATION_ERROR, plain.Code);
    }
}
