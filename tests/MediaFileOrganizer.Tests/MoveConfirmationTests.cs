using MediaFileOrganizer.Core;
using MediaFileOrganizer.Presentation;

namespace MediaFileOrganizer.Tests;

public class MoveConfirmationTests
{
    private static readonly OrganizationPlan Plan = new(new(@"C:\source", @"C:\destination", FolderLayout.YearMonthDay),
        new[] { new OrganizationPlanItem(@"C:\source\photo.tif", @"C:\destination\2024\02\29\photo.tif", PlanItemStatus.Ready, "Ready") });

    [Fact]
    public async Task MoveIsUnavailableWithoutAConfirmationProvider()
    {
        StubOrganizer service = new();
        OrganizationViewModel viewModel = Create(service);

        await viewModel.PreviewCommand.ExecuteAsync(null);

        Assert.True(viewModel.CopyCommand.CanExecute(null));
        Assert.False(viewModel.MoveCommand.CanExecute(null));
        Assert.Equal(0, service.MoveCalls);
    }

    [Fact]
    public async Task RefusedConfirmationLeavesFilesUntouchedAndPreviewReusable()
    {
        StubOrganizer service = new();
        int? confirmedCount = null;
        OrganizationViewModel viewModel = Create(service, count =>
        {
            confirmedCount = count;
            return Task.FromResult(false);
        });
        await viewModel.PreviewCommand.ExecuteAsync(null);

        await viewModel.MoveCommand.ExecuteAsync(null);

        Assert.Equal(1, confirmedCount);
        Assert.Equal(0, service.MoveCalls);
        Assert.Equal(0, service.CopyCalls);
        Assert.True(viewModel.CopyCommand.CanExecute(null));
        Assert.True(viewModel.MoveCommand.CanExecute(null));
        Assert.Equal("Move cancelled before execution. No files were changed.", viewModel.StatusMessage);
        Assert.Same(Plan.Items, viewModel.PreviewItems);
    }

    [Fact]
    public async Task ConfirmationGatesExecutionAndLocksOtherCommands()
    {
        StubOrganizer service = new();
        TaskCompletionSource<bool> confirmation = new(TaskCreationOptions.RunContinuationsAsynchronously);
        OrganizationViewModel viewModel = Create(service, _ => confirmation.Task);
        await viewModel.PreviewCommand.ExecuteAsync(null);

        Task move = viewModel.MoveCommand.ExecuteAsync(null);
        Assert.Equal(0, service.MoveCalls);
        Assert.True(viewModel.IsBusy);
        Assert.False(viewModel.CopyCommand.CanExecute(null));
        Assert.False(viewModel.PreviewCommand.CanExecute(null));
        Assert.False(viewModel.MoveCommand.CanExecute(null));
        confirmation.SetResult(true);
        await move;

        Assert.Equal(1, service.MoveCalls);
        Assert.Same(Plan, service.MovedPlan);
        Assert.Equal(0, service.CopyCalls);
        Assert.Equal(TransferItemStatus.Moved, Assert.Single(viewModel.Results).Status);
        Assert.Contains("1 moved", viewModel.StatusMessage);
        Assert.False(viewModel.MoveCommand.CanExecute(null));
        Assert.False(viewModel.CopyCommand.CanExecute(null));
        Assert.True(viewModel.IsIdle);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CancellationOrChangedSettingsWhileConfirmingPreventsMove(bool cancel)
    {
        StubOrganizer service = new();
        TaskCompletionSource<bool> confirmation = new(TaskCreationOptions.RunContinuationsAsynchronously);
        OrganizationViewModel viewModel = Create(service, _ => confirmation.Task);
        await viewModel.PreviewCommand.ExecuteAsync(null);
        Task move = viewModel.MoveCommand.ExecuteAsync(null);

        if (cancel) viewModel.MoveCancelCommand.Execute(null);
        else viewModel.DestinationFolder = @"C:\different";
        confirmation.SetResult(true);
        await move;

        Assert.Equal(0, service.MoveCalls);
        Assert.Empty(viewModel.Results);
        Assert.True(viewModel.IsIdle);
    }

    [Fact]
    public async Task ChangingConflictPolicyWhileConfirmingPreventsMove()
    {
        StubOrganizer service = new();
        TaskCompletionSource<bool> confirmation = new(TaskCreationOptions.RunContinuationsAsynchronously);
        OrganizationViewModel viewModel = Create(service, _ => confirmation.Task);
        await viewModel.PreviewCommand.ExecuteAsync(null);
        Task move = viewModel.MoveCommand.ExecuteAsync(null);

        viewModel.SelectedConflictPolicy = OrganizationViewModel.ConflictPolicies[1];
        confirmation.SetResult(true);
        await move;

        Assert.Equal(0, service.MoveCalls);
        Assert.False(viewModel.CopyCommand.CanExecute(null));
        Assert.False(viewModel.MoveCommand.CanExecute(null));
        Assert.True(viewModel.IsIdle);
    }

    [Fact]
    public async Task CopyDoesNotPromptForMoveOrDeleteSources()
    {
        StubOrganizer service = new();
        int prompts = 0;
        OrganizationViewModel viewModel = Create(service, _ =>
        {
            prompts++;
            return Task.FromResult(true);
        });
        await viewModel.PreviewCommand.ExecuteAsync(null);

        await viewModel.CopyCommand.ExecuteAsync(null);

        Assert.Equal(0, prompts);
        Assert.Equal(0, service.MoveCalls);
        Assert.Equal(1, service.CopyCalls);
        Assert.Contains("Originals retained", viewModel.StatusMessage);
    }

    [Fact]
    public async Task FailedConfirmationShowsErrorAndDoesNotConsumePreview()
    {
        StubOrganizer service = new();
        OrganizationViewModel viewModel = Create(service, _ => Task.FromException<bool>(new OrganizationException("Confirmation unavailable.")));
        await viewModel.PreviewCommand.ExecuteAsync(null);

        await viewModel.MoveCommand.ExecuteAsync(null);

        Assert.Equal(0, service.MoveCalls);
        Assert.Equal("Confirmation unavailable.", viewModel.StatusMessage);
        Assert.True(viewModel.CopyCommand.CanExecute(null));
        Assert.True(viewModel.IsIdle);
    }

    [Fact]
    public async Task MoveCancellationForwardsTokenAndDisplaysPartialOutcomes()
    {
        TaskCompletionSource<TransferReport> pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        StubOrganizer service = new() { PendingMove = pending.Task };
        OrganizationViewModel viewModel = Create(service, _ => Task.FromResult(true));
        await viewModel.PreviewCommand.ExecuteAsync(null);
        Task move = viewModel.MoveCommand.ExecuteAsync(null);

        viewModel.MoveCancelCommand.Execute(null);
        Assert.True(service.Token.IsCancellationRequested);
        pending.SetResult(new(new[] { new TransferItemResult("source", "target", TransferItemStatus.CopiedSourceRetained, "Cancelled after copy.") }));
        await move;

        Assert.Contains("0 moved", viewModel.StatusMessage);
        Assert.Contains("1 copied with source retained", viewModel.StatusMessage);
        Assert.Equal(TransferItemStatus.CopiedSourceRetained, Assert.Single(viewModel.Results).Status);
        Assert.False(viewModel.MoveCommand.CanExecute(null));
        Assert.True(viewModel.PreviewCommand.CanExecute(null));
    }

    private static OrganizationViewModel Create(StubOrganizer service, Func<int, Task<bool>>? confirm = null) => new(service, confirm)
    {
        SourceFolder = Plan.Options.SourceFolder,
        DestinationFolder = Plan.Options.DestinationFolder
    };

    private sealed class StubOrganizer : IMediaOrganizer
    {
        public int MoveCalls { get; private set; }
        public int CopyCalls { get; private set; }
        public OrganizationPlan? MovedPlan { get; private set; }
        public CancellationToken Token { get; private set; }
        public Task<TransferReport>? PendingMove { get; init; }

        public Task<OrganizationPlan> PreviewAsync(OrganizationOptions options, IProgress<OrganizationProgress>? progress = null, CancellationToken cancellationToken = default) => Task.FromResult(Plan);

        public Task<TransferReport> CopyAsync(OrganizationPlan plan, IProgress<OrganizationProgress>? progress = null, CancellationToken cancellationToken = default)
        {
            CopyCalls++;
            return Task.FromResult(new TransferReport(new[] { new TransferItemResult("source", "target", TransferItemStatus.Copied, "Copied") }));
        }

        public Task<TransferReport> MoveAsync(OrganizationPlan plan, IProgress<OrganizationProgress>? progress = null, CancellationToken cancellationToken = default)
        {
            MoveCalls++;
            MovedPlan = plan;
            Token = cancellationToken;
            return PendingMove ?? Task.FromResult(new TransferReport(new[] { new TransferItemResult("source", "target", TransferItemStatus.Moved, "Moved") }));
        }
    }
}
