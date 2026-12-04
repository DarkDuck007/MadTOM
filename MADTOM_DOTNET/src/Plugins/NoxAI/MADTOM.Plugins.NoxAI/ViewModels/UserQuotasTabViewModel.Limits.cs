using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Grpc.Core;
using MADTOM.Plugins.NoxAI.Proto.V1;

namespace MADTOM.Plugins.NoxAI.ViewModels;

public sealed record QuotaSubjectFilterOption(string Value, string Label)
{
    public override string ToString() => Label;
}

public sealed partial class QuotaSubjectRow : ObservableObject
{
    public string Kind { get; init; } = string.Empty;
    public long Id { get; init; }
    public string Name { get; init; } = string.Empty;
    public string Username { get; init; } = string.Empty;
    public string ChatType { get; init; } = string.Empty;
    public string LastSeen { get; init; } = string.Empty;
    public int Overrides { get; init; }
    public bool Admin { get; init; }
    public bool Exempt { get; init; }

    public QuotaSubjectRow()
    {
    }

    public QuotaSubjectRow(NoxQuotaSubject proto)
    {
        Kind = proto.Kind ?? string.Empty;
        Id = proto.Id;
        Name = proto.Name ?? string.Empty;
        Username = proto.Username ?? string.Empty;
        ChatType = proto.ChatType ?? string.Empty;
        LastSeen = proto.LastSeen ?? string.Empty;
        Overrides = proto.Overrides;
        Admin = proto.Admin;
        Exempt = proto.Exempt;
    }

    public static QuotaSubjectRow FromProto(NoxQuotaSubject proto) => new(proto);

    public string Display => string.IsNullOrWhiteSpace(Name)
        ? Id.ToString(CultureInfo.InvariantCulture)
        : Name;

    public string Subtitle
    {
        get
        {
            string idText = Id.ToString(CultureInfo.InvariantCulture);
            if (string.Equals(Kind, "user", StringComparison.OrdinalIgnoreCase))
            {
                return string.IsNullOrWhiteSpace(Username)
                    ? idText
                    : $"@{Username.TrimStart('@')} · {idText}";
            }

            return string.IsNullOrWhiteSpace(ChatType)
                ? idText
                : $"{ChatType} · {idText}";
        }
    }

    public string Badge => Admin ? "ADMIN" : Exempt ? "EXEMPT" : string.Empty;

    public string OverridesDisplay => Overrides <= 0
        ? string.Empty
        : Overrides == 1
            ? "1 override"
            : $"{Overrides} overrides";
}

public sealed partial class QuotaLimitRow : ObservableObject
{
    public string Key { get; init; } = string.Empty;
    public string Group { get; init; } = string.Empty;
    public string Label { get; init; } = string.Empty;
    public string Unit { get; init; } = string.Empty;
    public string Window { get; init; } = string.Empty;
    public string Note { get; init; } = string.Empty;
    public double DefaultValue { get; init; }
    public double? OverrideValue { get; init; }
    public double EffectiveValue { get; init; }
    public double? Used { get; init; }
    public string UpdatedAt { get; init; } = string.Empty;
    public bool IsFirstInGroup { get; init; }

    [ObservableProperty] private string _editText = string.Empty;
    [ObservableProperty] private bool _editFlag;

    public QuotaLimitRow()
    {
    }

    public QuotaLimitRow(NoxQuotaLimit proto, bool isFirstInGroup = false)
    {
        Key = proto.Key ?? string.Empty;
        Group = proto.Group ?? string.Empty;
        Label = proto.Label ?? string.Empty;
        Unit = proto.Unit ?? string.Empty;
        Window = proto.Window ?? string.Empty;
        Note = proto.Note ?? string.Empty;
        DefaultValue = proto.DefaultValue;
        OverrideValue = proto.HasOverrideValue ? proto.OverrideValue : null;
        EffectiveValue = proto.EffectiveValue;
        Used = proto.HasUsed ? proto.Used : null;
        UpdatedAt = proto.UpdatedAt ?? string.Empty;
        IsFirstInGroup = isFirstInGroup;

        _editText = UserQuotasTabViewModel.FormatNumber(OverrideValue ?? DefaultValue);
        _editFlag = EffectiveValue != 0;
    }

    public static QuotaLimitRow FromProto(NoxQuotaLimit proto) => new(proto, false);
    public static QuotaLimitRow FromProto(NoxQuotaLimit proto, bool isFirstInGroup) => new(proto, isFirstInGroup);

    public bool IsFlag => string.Equals(Unit, "flag", StringComparison.OrdinalIgnoreCase);
    public bool HasOverride => OverrideValue.HasValue;

    public string DefaultDisplay => UserQuotasTabViewModel.FormatLimitValue(DefaultValue, Unit, Key);

    public string OverrideDisplay => OverrideValue.HasValue
        ? UserQuotasTabViewModel.FormatLimitValue(OverrideValue.Value, Unit, Key)
        : "—";

    public string EffectiveDisplay => UserQuotasTabViewModel.FormatLimitValue(EffectiveValue, Unit, Key);

    public string UsedDisplay => !Used.HasValue
        ? "—"
        : IsFlag
            ? UserQuotasTabViewModel.FormatNumber(Used.Value)
            : $"{UserQuotasTabViewModel.FormatNumber(Used.Value)} / {EffectiveDisplay}";
}

public sealed partial class UserQuotasTabViewModel
{
    private CancellationTokenSource? _subjectSearchDebounceCts;
    private bool _suppressSubjectAutoRefresh;
    private bool _suppressSubjectSelectionLoad;

    public IReadOnlyList<QuotaSubjectFilterOption> SubjectFilterOptions { get; } = new[]
    {
        new QuotaSubjectFilterOption("user", "Users"),
        new QuotaSubjectFilterOption("chat", "Chats"),
        new QuotaSubjectFilterOption("overridden", "Overridden")
    };

    [ObservableProperty] private QuotaSubjectFilterOption _selectedSubjectFilter = null!;

    public ObservableCollection<QuotaSubjectRow> Subjects { get; } = new();

    [ObservableProperty] private string _subjectSearchText = string.Empty;
    [ObservableProperty] private QuotaSubjectRow? _selectedSubject;

    public ObservableCollection<QuotaLimitRow> SubjectLimits { get; } = new();

    [ObservableProperty] private bool _hasSubject;
    [ObservableProperty] private string _subjectHeader = string.Empty;
    [ObservableProperty] private bool _subjectAdmin;
    [ObservableProperty] private bool _subjectExempt;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLimitsError))]
    private string _limitsErrorMessage = string.Empty;

    public bool HasLimitsError => !string.IsNullOrWhiteSpace(LimitsErrorMessage);

    public static string FormatNumber(double v)
    {
        if (double.IsNaN(v) || double.IsInfinity(v))
        {
            return v.ToString(CultureInfo.InvariantCulture);
        }

        if (v == 0)
        {
            return "0";
        }

        return Math.Abs(v) >= 1e15
            ? v.ToString("G15", CultureInfo.InvariantCulture)
            : v.ToString("0.######", CultureInfo.InvariantCulture);
    }

    public static string FormatLimitValue(double value, string unit, string key)
    {
        if (string.Equals(unit, "flag", StringComparison.OrdinalIgnoreCase))
        {
            return value != 0 ? "Yes" : "No";
        }

        if (value <= 0)
        {
            return string.Equals(key, "channels.posts_per_day", StringComparison.Ordinal)
                ? "Off"
                : "Unlimited";
        }

        string num = FormatNumber(value);
        return string.IsNullOrWhiteSpace(unit) ? num : $"{num} {unit}";
    }

    partial void OnSelectedSubjectFilterChanged(QuotaSubjectFilterOption value)
    {
        if (_suppressSubjectAutoRefresh || GetActiveNode() == null) return;
        _ = RefreshSubjectsAsync();
    }

    partial void OnSubjectSearchTextChanged(string value)
    {
        if (_suppressSubjectAutoRefresh) return;
        CancelSubjectSearchDebounce();
        if (GetActiveNode() == null) return;

        var cts = new CancellationTokenSource();
        _subjectSearchDebounceCts = cts;
        _ = DebouncedRefreshSubjectsAsync(cts);
    }

    partial void OnSelectedSubjectChanged(QuotaSubjectRow? value)
    {
        if (value == null)
        {
            ClearSelectedSubjectLimits();
            return;
        }

        string idText = value.Id.ToString(CultureInfo.InvariantCulture);
        if (string.Equals(value.Kind, "user", StringComparison.OrdinalIgnoreCase))
        {
            EditorUserIdText = idText;
        }
        else if (string.Equals(value.Kind, "chat", StringComparison.OrdinalIgnoreCase))
        {
            EditorChatIdText = idText;
        }

        if (!_suppressSubjectSelectionLoad && GetActiveNode() != null)
        {
            _ = LoadSubjectLimitsAsync();
        }
    }

    private async Task DebouncedRefreshSubjectsAsync(CancellationTokenSource cts)
    {
        try
        {
            await Task.Delay(300, cts.Token);
            if (cts.IsCancellationRequested) return;
            await RefreshSubjectsAsync();
        }
        catch (OperationCanceledException)
        {
            // Superseded by newer search text or disposal.
        }
        finally
        {
            if (ReferenceEquals(_subjectSearchDebounceCts, cts))
            {
                _subjectSearchDebounceCts = null;
            }

            cts.Dispose();
        }
    }

    private void CancelSubjectSearchDebounce()
    {
        var cts = Interlocked.Exchange(ref _subjectSearchDebounceCts, null);
        if (cts != null)
        {
            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    private void ClearSelectedSubjectLimits()
    {
        SubjectLimits.Clear();
        HasSubject = false;
        SubjectHeader = string.Empty;
        SubjectAdmin = false;
        SubjectExempt = false;
        LimitsErrorMessage = string.Empty;
    }

    private void ClearLimitsState()
    {
        CancelSubjectSearchDebounce();
        Subjects.Clear();
        SelectedSubject = null;
        ClearSelectedSubjectLimits();
    }

    private static string FormatSubjectHeader(string kind, long id, string name, string chatType)
    {
        string idText = id.ToString(CultureInfo.InvariantCulture);
        string title = string.IsNullOrWhiteSpace(name) ? idText : $"{name} ({idText})";
        string suffix = string.Equals(kind, "user", StringComparison.OrdinalIgnoreCase)
            ? "user"
            : string.IsNullOrWhiteSpace(chatType) ? "chat" : chatType;
        return $"{title} · {suffix}";
    }

    public bool TryBuildSetLimitRequest(QuotaLimitRow row, out NoxSetQuotaLimitRequest request, out string error)
    {
        request = new NoxSetQuotaLimitRequest();
        error = string.Empty;

        if (SelectedSubject == null)
        {
            error = "Select a user or chat first.";
            return false;
        }

        if (row == null)
        {
            error = "Select a limit first.";
            return false;
        }

        double value;
        if (row.IsFlag)
        {
            value = row.EditFlag ? 1 : 0;
        }
        else
        {
            if (!double.TryParse(
                    row.EditText?.Trim(),
                    NumberStyles.Float,
                    CultureInfo.InvariantCulture,
                    out value)
                || double.IsNaN(value)
                || double.IsInfinity(value)
                || value < 0)
            {
                error = "Value must be a number >= 0 (0 = unlimited).";
                return false;
            }
        }

        request = new NoxSetQuotaLimitRequest
        {
            Kind = SelectedSubject.Kind,
            Id = SelectedSubject.Id,
            Key = row.Key,
            Value = value,
            Reset = false
        };
        return true;
    }

    [RelayCommand]
    public async Task RefreshSubjectsAsync()
    {
        var node = GetActiveNode();
        if (node == null) return;

        string filterValue = SelectedSubjectFilter?.Value ?? "user";
        bool onlyOverridden = string.Equals(filterValue, "overridden", StringComparison.OrdinalIgnoreCase);
        string kind = onlyOverridden ? string.Empty : filterValue;
        string query = SubjectSearchText?.Trim() ?? string.Empty;

        try
        {
            var client = _nodeManager.GetClient(node);
            var res = await client.ListQuotaSubjectsAsync(new NoxQuotaSubjectsRequest
            {
                Kind = kind,
                Query = query,
                Limit = 100,
                OnlyOverridden = onlyOverridden
            }).ResponseAsync;

            if (!string.IsNullOrWhiteSpace(res.Error))
            {
                await DispatchUiAsync(() => LimitsErrorMessage = res.Error);
                return;
            }

            var mapped = res.Subjects.Select(QuotaSubjectRow.FromProto).ToList();

            await DispatchUiAsync(() =>
            {
                string? prevKind = SelectedSubject?.Kind;
                long? prevId = SelectedSubject?.Id;

                Subjects.Clear();
                foreach (var subject in mapped)
                {
                    Subjects.Add(subject);
                }

                if (prevKind != null && prevId.HasValue)
                {
                    var match = Subjects.FirstOrDefault(s =>
                        string.Equals(s.Kind, prevKind, StringComparison.OrdinalIgnoreCase) && s.Id == prevId.Value);

                    if (match != null)
                    {
                        _suppressSubjectSelectionLoad = true;
                        try
                        {
                            SelectedSubject = match;
                        }
                        finally
                        {
                            _suppressSubjectSelectionLoad = false;
                        }
                    }
                    else
                    {
                        SelectedSubject = null;
                    }
                }

                LimitsErrorMessage = string.Empty;
            });
        }
        catch (RpcException ex)
        {
            await DispatchUiAsync(() => LimitsErrorMessage = FormatRpcError(ex));
        }
        catch (Exception ex)
        {
            await DispatchUiAsync(() => LimitsErrorMessage = ex.Message);
        }
    }

    [RelayCommand]
    public async Task LoadSubjectLimitsAsync()
    {
        var subject = SelectedSubject;
        if (subject == null) return;

        var node = GetActiveNode();
        if (node == null) return;

        try
        {
            var client = _nodeManager.GetClient(node);
            var res = await client.GetQuotaLimitsAsync(new NoxQuotaLimitsRequest
            {
                Kind = subject.Kind,
                Id = subject.Id
            }).ResponseAsync;

            if (!string.IsNullOrWhiteSpace(res.Error))
            {
                await DispatchUiAsync(() => LimitsErrorMessage = res.Error);
                return;
            }

            var mapped = new List<QuotaLimitRow>(res.Limits.Count);
            string? prevGroup = null;
            foreach (var limit in res.Limits)
            {
                string group = limit.Group ?? string.Empty;
                bool isFirst = !string.Equals(group, prevGroup, StringComparison.Ordinal);
                prevGroup = group;
                mapped.Add(QuotaLimitRow.FromProto(limit, isFirst));
            }

            await DispatchUiAsync(() =>
            {
                if (SelectedSubject != null &&
                    (!string.Equals(SelectedSubject.Kind, subject.Kind, StringComparison.OrdinalIgnoreCase) ||
                     SelectedSubject.Id != subject.Id))
                {
                    return;
                }

                string kind = !string.IsNullOrWhiteSpace(res.Kind) ? res.Kind : subject.Kind;
                long id = res.Id != 0 ? res.Id : subject.Id;
                string name = !string.IsNullOrWhiteSpace(res.Name) ? res.Name : subject.Name;
                string chatType = !string.IsNullOrWhiteSpace(res.ChatType) ? res.ChatType : subject.ChatType;

                HasSubject = true;
                SubjectHeader = FormatSubjectHeader(kind, id, name, chatType);
                SubjectAdmin = res.Admin;
                SubjectExempt = res.Exempt;

                SubjectLimits.Clear();
                foreach (var row in mapped)
                {
                    SubjectLimits.Add(row);
                }

                LimitsErrorMessage = string.Empty;
            });
        }
        catch (RpcException ex)
        {
            await DispatchUiAsync(() => LimitsErrorMessage = FormatRpcError(ex));
        }
        catch (Exception ex)
        {
            await DispatchUiAsync(() => LimitsErrorMessage = ex.Message);
        }
    }

    [RelayCommand]
    public async Task SetLimitAsync(QuotaLimitRow? row)
    {
        if (row == null) return;

        if (!TryBuildSetLimitRequest(row, out var req, out var validationError))
        {
            await DispatchUiAsync(() => LimitsErrorMessage = validationError);
            return;
        }

        var node = GetActiveNode();
        if (node == null) return;

        IsBusy = true;
        try
        {
            await DispatchUiAsync(() => LimitsErrorMessage = string.Empty);

            var client = _nodeManager.GetClient(node);
            var res = await client.SetQuotaLimitAsync(req).ResponseAsync;

            if (!string.IsNullOrWhiteSpace(res.Error))
            {
                await DispatchUiAsync(() => LimitsErrorMessage = res.Error);
                return;
            }

            if (!res.Ok)
            {
                await DispatchUiAsync(() => LimitsErrorMessage = $"Failed to set limit '{req.Key}'.");
                return;
            }

            await LoadSubjectLimitsAsync();
            if (req.Key.StartsWith("llm.", StringComparison.Ordinal))
            {
                await RefreshAsync();
            }
            else
            {
                await RefreshSubjectsAsync();
            }

            string label = string.IsNullOrWhiteSpace(row.Label) ? req.Key : row.Label;
            await DispatchUiAsync(() =>
            {
                if (!string.IsNullOrWhiteSpace(res.Warning))
                {
                    SetSuccess(res.Warning);
                }
                else
                {
                    SetSuccess($"Updated {label} for {SubjectHeader}.");
                }
            });
        }
        catch (RpcException ex)
        {
            await DispatchUiAsync(() => LimitsErrorMessage = FormatRpcError(ex));
        }
        catch (Exception ex)
        {
            await DispatchUiAsync(() => LimitsErrorMessage = ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public Task ResetLimitAsync(QuotaLimitRow? row)
    {
        if (row == null) return Task.CompletedTask;

        var subject = SelectedSubject;
        if (subject == null)
        {
            return DispatchUiAsync(() => LimitsErrorMessage = "Select a user or chat first.");
        }

        string kind = subject.Kind;
        long id = subject.Id;
        string key = row.Key;
        string label = string.IsNullOrWhiteSpace(row.Label) ? key : row.Label;

        return ExecuteWithConfirmAsync(
            "Reset Limit Override",
            $"Reset '{label}' to its default value?",
            () => ResetLimitCoreAsync(kind, id, key, label));
    }

    private async Task ResetLimitCoreAsync(string kind, long id, string key, string label)
    {
        var node = GetActiveNode();
        if (node == null) return;

        IsBusy = true;
        try
        {
            await DispatchUiAsync(() => LimitsErrorMessage = string.Empty);

            var client = _nodeManager.GetClient(node);
            var res = await client.SetQuotaLimitAsync(new NoxSetQuotaLimitRequest
            {
                Kind = kind,
                Id = id,
                Key = key,
                Value = 0,
                Reset = true
            }).ResponseAsync;

            if (!string.IsNullOrWhiteSpace(res.Error))
            {
                await DispatchUiAsync(() => LimitsErrorMessage = res.Error);
                return;
            }

            if (!res.Ok)
            {
                await DispatchUiAsync(() => LimitsErrorMessage = $"Failed to reset limit '{key}'.");
                return;
            }

            await LoadSubjectLimitsAsync();
            if (key.StartsWith("llm.", StringComparison.Ordinal))
            {
                await RefreshAsync();
            }
            else
            {
                await RefreshSubjectsAsync();
            }

            await DispatchUiAsync(() =>
            {
                if (!string.IsNullOrWhiteSpace(res.Warning))
                {
                    SetSuccess(res.Warning);
                }
                else
                {
                    SetSuccess($"Reset {label} to default.");
                }
            });
        }
        catch (RpcException ex)
        {
            await DispatchUiAsync(() => LimitsErrorMessage = FormatRpcError(ex));
        }
        catch (Exception ex)
        {
            await DispatchUiAsync(() => LimitsErrorMessage = ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task SelectUserSubjectAsync(long userId)
    {
        if (userId <= 0) return;

        CancelSubjectSearchDebounce();
        string idText = userId.ToString(CultureInfo.InvariantCulture);

        await DispatchUiAsync(() =>
        {
            _suppressSubjectAutoRefresh = true;
            try
            {
                var usersOption = SubjectFilterOptions.FirstOrDefault(o => o.Value == "user") ?? SubjectFilterOptions[0];
                if (SelectedSubjectFilter != usersOption)
                {
                    SelectedSubjectFilter = usersOption;
                }

                SubjectSearchText = idText;
            }
            finally
            {
                _suppressSubjectAutoRefresh = false;
            }
        });

        await RefreshSubjectsAsync();

        QuotaSubjectRow? selected = null;
        await DispatchUiAsync(() =>
        {
            selected = Subjects.FirstOrDefault(s =>
                string.Equals(s.Kind, "user", StringComparison.OrdinalIgnoreCase) && s.Id == userId);

            if (selected == null)
            {
                selected = new QuotaSubjectRow
                {
                    Kind = "user",
                    Id = userId
                };
                Subjects.Insert(0, selected);
            }

            _suppressSubjectSelectionLoad = true;
            try
            {
                SelectedSubject = selected;
            }
            finally
            {
                _suppressSubjectSelectionLoad = false;
            }
        });

        if (selected != null && GetActiveNode() != null)
        {
            await LoadSubjectLimitsAsync();
        }
    }

    [RelayCommand]
    public Task SelectOverrideSubjectAsync(QuotaOverrideRow? row)
    {
        if (row == null) return Task.CompletedTask;
        return SelectUserSubjectAsync(row.UserId);
    }

    [RelayCommand]
    public Task SelectBanSubjectAsync(BanRow? row)
    {
        if (row == null) return Task.CompletedTask;
        return SelectUserSubjectAsync(row.UserId);
    }
}
