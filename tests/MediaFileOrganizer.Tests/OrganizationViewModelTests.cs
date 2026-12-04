using MediaFileOrganizer.Core;
using MediaFileOrganizer.Presentation;

namespace MediaFileOrganizer.Tests;

public class OrganizationViewModelTests
{
    private static readonly OrganizationPlan Plan = new(new(@"C:\source", @"C:\target", FolderLayout.YearMonthDay),
        new[] { new OrganizationPlanItem(@"C:\source\photo.tif", @"C:\target\2024\02\29\photo.tif", PlanItemStatus.Ready, "Ready") });

    [Fact]
    public void CommandsRequireValidInputsAndPreview()
    {
        OrganizationViewModel viewModel = new(new StubOrganizer());
        Assert.False(viewModel.PreviewCommand.CanExecute(null));
        Assert.False(viewModel.CopyCommand.CanExecute(null));
        viewModel.SourceFolder = @"C:\source";
        Assert.False(viewModel.PreviewCommand.CanExecute(null));
        viewModel.DestinationFolder = @"C:\target";
        Assert.True(viewModel.PreviewCommand.CanExecute(null));
        viewModel.SelectedLayout = null;
        Assert.False(viewModel.PreviewCommand.CanExecute(null));
        viewModel.SelectedLayout = new((FolderLayout)999, "Invalid");
        Assert.False(viewModel.PreviewCommand.CanExecute(null));
    }

    [Fact]
    public async Task PreviewDoesNotCopyAndCopyRequiresASeparateCommand()
    {
        StubOrganizer service = new();
        OrganizationViewModel viewModel = Create(service);

        await viewModel.PreviewCommand.ExecuteAsync(null);

        Assert.Same(Plan.Items, viewModel.PreviewItems);
        Assert.True(viewModel.CopyCommand.CanExecute(null));
        Assert.Equal(0, service.CopyCalls);
        Assert.Equal(Plan.Options, service.LastOptions);
        await viewModel.CopyCommand.ExecuteAsync(null);
        Assert.Equal(1, service.CopyCalls);
        Assert.Same(Plan, service.CopiedPlan);
        Assert.Equal(TransferItemStatus.Copied, Assert.Single(viewModel.Results).Status);
        Assert.Contains("1 copied", viewModel.StatusMessage);
        Assert.False(viewModel.CopyCommand.CanExecute(null));
        Assert.True(viewModel.PreviewCommand.CanExecute(null));
    }

    [Theory]
    [InlineData("source")]
    [InlineData("destination")]
    [InlineData("layout")]
    [InlineData("policy")]
    public async Task SettingsChangesInvalidateAnApprovedPreview(string setting)
    {
        OrganizationViewModel viewModel = Create(new StubOrganizer());
        await viewModel.PreviewCommand.ExecuteAsync(null);
        Assert.True(viewModel.CopyCommand.CanExecute(null));

        switch (setting)
        {
            case "source": viewModel.SourceFolder = @"C:\other-source"; break;
            case "destination": viewModel.DestinationFolder = @"C:\other-target"; break;
            case "layout": viewModel.SelectedLayout = FolderPreviewViewModel.Layouts[0]; break;
            case "policy": viewModel.SelectedConflictPolicy = OrganizationViewModel.ConflictPolicies[1]; break;
        }

        Assert.False(viewModel.CopyCommand.CanExecute(null));
        Assert.Empty(viewModel.PreviewItems);
        Assert.Contains("Settings changed", viewModel.StatusMessage);
    }

    [Fact]
    public async Task BusyPreviewDisablesCopyAndSettingsAndDiscardsStaleResults()
    {
        TaskCompletionSource<OrganizationPlan> pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        OrganizationViewModel viewModel = Create(new StubOrganizer { PendingPreview = pending.Task });
        Task preview = viewModel.PreviewCommand.ExecuteAsync(null);
        Assert.True(viewModel.IsBusy);
        Assert.False(viewModel.IsIdle);
        Assert.False(viewModel.PreviewCommand.CanExecute(null));
        Assert.False(viewModel.CopyCommand.CanExecute(null));

        viewModel.SourceFolder = @"C:\different";
        pending.SetResult(Plan);
        await preview;

        Assert.Empty(viewModel.PreviewItems);
        Assert.False(viewModel.CopyCommand.CanExecute(null));
        Assert.True(viewModel.IsIdle);
    }

    [Fact]
    public async Task CancelledPreviewCannotEnableCopyEvenIfReaderReturnsAPlan()
    {
        TaskCompletionSource<OrganizationPlan> pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        StubOrganizer service = new() { PendingPreview = pending.Task };
        OrganizationViewModel viewModel = Create(service);
        Task preview = viewModel.PreviewCommand.ExecuteAsync(null);

        viewModel.PreviewCancelCommand.Execute(null);
        Assert.True(service.Token.IsCancellationRequested);
        pending.SetResult(Plan);
        await preview;

        Assert.Empty(viewModel.PreviewItems);
        Assert.False(viewModel.CopyCommand.CanExecute(null));
        Assert.Equal("Preview cancelled. No files were copied.", viewModel.StatusMessage);
    }

    [Fact]
    public async Task ValidationFailureIsDisplayedAndCommandsRecover()
    {
        OrganizationViewModel viewModel = Create(new StubOrganizer { Failure = new OrganizationException("Unsafe source folder.") });

        await viewModel.PreviewCommand.ExecuteAsync(null);

        Assert.Equal("Unsafe source folder.", viewModel.StatusMessage);
        Assert.False(viewModel.CopyCommand.CanExecute(null));
        Assert.True(viewModel.PreviewCommand.CanExecute(null));
        Assert.True(viewModel.IsIdle);
    }

    [Theory]
    [InlineData(PlanItemStatus.Conflict)]
    [InlineData(PlanItemStatus.Error)]
    [InlineData(PlanItemStatus.Skipped)]
    public async Task PlansWithNoReadyItemsCannotCopy(PlanItemStatus status)
    {
        OrganizationPlan plan = Plan with { Items = new[] { Plan.Items[0] with { Status = status } } };
        OrganizationViewModel viewModel = Create(new StubOrganizer { Response = plan });

        await viewModel.PreviewCommand.ExecuteAsync(null);

        Assert.False(viewModel.CopyCommand.CanExecute(null));
        Assert.Contains("0 ready", viewModel.StatusMessage);
    }

    [Fact]
    public async Task CopyCancellationIsForwardedAndPartialOutcomesAreDisplayed()
    {
        TaskCompletionSource<TransferReport> pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        StubOrganizer service = new() { PendingCopy = pending.Task };
        OrganizationViewModel viewModel = Create(service);
        await viewModel.PreviewCommand.ExecuteAsync(null);
        Task copy = viewModel.CopyCommand.ExecuteAsync(null);
        Assert.False(viewModel.PreviewCommand.CanExecute(null));
        Assert.True(viewModel.CopyCancelCommand.CanExecute(null));

        viewModel.CopyCancelCommand.Execute(null);
        Assert.True(service.Token.IsCancellationRequested);
        pending.SetResult(new(new[]
        {
            new TransferItemResult("a", "b", TransferItemStatus.Copied, "Copied"),
            new TransferItemResult("c", "d", TransferItemStatus.Cancelled, "Cancelled")
        }));
        await copy;

        Assert.Equal(2, viewModel.Results.Count);
        Assert.Contains("1 copied", viewModel.StatusMessage);
        Assert.Contains("1 cancelled", viewModel.StatusMessage);
        Assert.False(viewModel.CopyCommand.CanExecute(null));
        Assert.True(viewModel.IsIdle);
    }

    [Fact]
    public async Task ConflictPolicyDefaultsToSkipAndMustBeValidBeforePreview()
    {
        StubOrganizer service = new();
        OrganizationViewModel viewModel = Create(service);
        Assert.Equal(ConflictPolicy.Skip, viewModel.SelectedConflictPolicy!.Policy);
        viewModel.SelectedConflictPolicy = null;
        Assert.False(viewModel.PreviewCommand.CanExecute(null));
        viewModel.SelectedConflictPolicy = new((ConflictPolicy)999, "Invalid");
        Assert.False(viewModel.PreviewCommand.CanExecute(null));

        viewModel.SelectedConflictPolicy = OrganizationViewModel.ConflictPolicies[1];
        await viewModel.PreviewCommand.ExecuteAsync(null);

        Assert.Equal(ConflictPolicy.KeepBoth, service.LastOptions!.ConflictPolicy);
        Assert.Contains("0 numbered filenames", viewModel.StatusMessage);
    }

    [Fact]
    public async Task ChangingPolicyDuringPreviewDiscardsTheStalePlan()
    {
        TaskCompletionSource<OrganizationPlan> pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        OrganizationViewModel viewModel = Create(new StubOrganizer { PendingPreview = pending.Task });
        Task preview = viewModel.PreviewCommand.ExecuteAsync(null);
        viewModel.SelectedConflictPolicy = OrganizationViewModel.ConflictPolicies[1];
        pending.SetResult(Plan);
        await preview;

        Assert.Empty(viewModel.PreviewItems);
        Assert.False(viewModel.CopyCommand.CanExecute(null));
        Assert.True(viewModel.IsIdle);
    }

    private static OrganizationViewModel Create(StubOrganizer service) => new(service)
    {
        SourceFolder = Plan.Options.SourceFolder,
        DestinationFolder = Plan.Options.DestinationFolder
    };

    private sealed class StubOrganizer : IMediaOrganizer
    {
        public OrganizationPlan Response { get; init; } = Plan;
        public Task<OrganizationPlan>? PendingPreview { get; init; }
        public Task<TransferReport>? PendingCopy { get; init; }
        public OrganizationException? Failure { get; init; }
        public OrganizationOptions? LastOptions { get; private set; }
        public OrganizationPlan? CopiedPlan { get; private set; }
        public int CopyCalls { get; private set; }
        public CancellationToken Token { get; private set; }

        public Task<OrganizationPlan> PreviewAsync(OrganizationOptions options, IProgress<OrganizationProgress>? progress = null, CancellationToken cancellationToken = default)
        {
            LastOptions = options;
            Token = cancellationToken;
            if (Failure is not null) return Task.FromException<OrganizationPlan>(Failure);
            return PendingPreview ?? Task.FromResult(Response);
        }

        public Task<TransferReport> CopyAsync(OrganizationPlan plan, IProgress<OrganizationProgress>? progress = null, CancellationToken cancellationToken = default)
        {
            CopyCalls++;
            CopiedPlan = plan;
            Token = cancellationToken;
            return PendingCopy ?? Task.FromResult(new TransferReport(new[]
            {
                new TransferItemResult(plan.Items[0].SourcePath, plan.Items[0].DestinationPath, TransferItemStatus.Copied, "Copied")
            }));
        }

        public Task<TransferReport> MoveAsync(OrganizationPlan plan, IProgress<OrganizationProgress>? progress = null, CancellationToken cancellationToken = default) => throw new InvalidOperationException("These copy tests must not invoke move.");
    }
}
