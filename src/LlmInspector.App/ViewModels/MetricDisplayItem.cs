using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using LlmInspector.Core.Collections;
using LlmInspector.Core.Metrics;

namespace LlmInspector.App.ViewModels;

public sealed record MetricTileDisplay(
    string Label,
    string ValueText,
    string ReliabilityTag,
    string ReliabilityLabel,
    string SourceTooltip);

public sealed class GpuCardDisplay : ObservableObject
{
    private int _index;
    public int Index => _index;
    private string _name;
    public string Name => _name;
    private string _vendor;
    public string Vendor => _vendor;
    private string _utilizationText;
    public string UtilizationText => _utilizationText;
    private string _utilizationTag;
    public string UtilizationTag => _utilizationTag;
    private string _vramText;
    public string VramText => _vramText;
    private string _vramTag;
    public string VramTag => _vramTag;
    private string _memCtrlText;
    public string MemCtrlText => _memCtrlText;
    private string _memCtrlTag;
    public string MemCtrlTag => _memCtrlTag;
    private string _tempText;
    public string TempText => _tempText;
    private string _tempTag;
    public string TempTag => _tempTag;
    private string _powerText;
    public string PowerText => _powerText;
    private string _powerTag;
    public string PowerTag => _powerTag;
    private string _clocksText;
    public string ClocksText => _clocksText;
    private string _clocksTag;
    public string ClocksTag => _clocksTag;
    private string _pcieThroughputText;
    public string PcieThroughputText => _pcieThroughputText;
    private string _pcieLinkText;
    public string PcieLinkText => _pcieLinkText;
    private string _fanText;
    public string FanText => _fanText;
    public ObservableCollection<ProcessRowDisplay> Processes { get; }

    public GpuCardDisplay(
        int Index,
        string Name,
        string Vendor,
        string UtilizationText,
        string UtilizationTag,
        string VramText,
        string VramTag,
        string MemCtrlText,
        string MemCtrlTag,
        string TempText,
        string TempTag,
        string PowerText,
        string PowerTag,
        string ClocksText,
        string ClocksTag,
        string PcieThroughputText,
        string PcieLinkText,
        string FanText,
        IReadOnlyList<ProcessRowDisplay> Processes)
    {
        _index = Index;
        _name = Name;
        _vendor = Vendor;
        _utilizationText = UtilizationText;
        _utilizationTag = UtilizationTag;
        _vramText = VramText;
        _vramTag = VramTag;
        _memCtrlText = MemCtrlText;
        _memCtrlTag = MemCtrlTag;
        _tempText = TempText;
        _tempTag = TempTag;
        _powerText = PowerText;
        _powerTag = PowerTag;
        _clocksText = ClocksText;
        _clocksTag = ClocksTag;
        _pcieThroughputText = PcieThroughputText;
        _pcieLinkText = PcieLinkText;
        _fanText = FanText;
        this.Processes = new ObservableCollection<ProcessRowDisplay>(Processes);
    }

    public void UpdateFrom(GpuCardDisplay next)
    {
        SetProperty(ref _index, next.Index, nameof(Index));
        SetProperty(ref _name, next.Name, nameof(Name));
        SetProperty(ref _vendor, next.Vendor, nameof(Vendor));
        SetProperty(ref _utilizationText, next.UtilizationText, nameof(UtilizationText));
        SetProperty(ref _utilizationTag, next.UtilizationTag, nameof(UtilizationTag));
        SetProperty(ref _vramText, next.VramText, nameof(VramText));
        SetProperty(ref _vramTag, next.VramTag, nameof(VramTag));
        SetProperty(ref _memCtrlText, next.MemCtrlText, nameof(MemCtrlText));
        SetProperty(ref _memCtrlTag, next.MemCtrlTag, nameof(MemCtrlTag));
        SetProperty(ref _tempText, next.TempText, nameof(TempText));
        SetProperty(ref _tempTag, next.TempTag, nameof(TempTag));
        SetProperty(ref _powerText, next.PowerText, nameof(PowerText));
        SetProperty(ref _powerTag, next.PowerTag, nameof(PowerTag));
        SetProperty(ref _clocksText, next.ClocksText, nameof(ClocksText));
        SetProperty(ref _clocksTag, next.ClocksTag, nameof(ClocksTag));
        SetProperty(ref _pcieThroughputText, next.PcieThroughputText, nameof(PcieThroughputText));
        SetProperty(ref _pcieLinkText, next.PcieLinkText, nameof(PcieLinkText));
        SetProperty(ref _fanText, next.FanText, nameof(FanText));
        CollectionSync.ByKey(Processes, next.Processes, p => (p.Pid, p.Name),
            (current, incoming) => current.UpdateFrom(incoming));
    }
}

public sealed class ProcessRowDisplay : ObservableObject
{
    private int _pid;
    public int Pid => _pid;
    private string _name;
    public string Name => _name;
    private string _cpuOrEngineText;
    public string CpuOrEngineText => _cpuOrEngineText;
    private string _memoryOrVramText;
    public string MemoryOrVramText => _memoryOrVramText;
    private string _tag;
    public string Tag => _tag;
    private bool _isOllama;
    public bool IsOllama => _isOllama;

    public ProcessRowDisplay(
        int Pid,
        string Name,
        string CpuOrEngineText,
        string MemoryOrVramText,
        string Tag,
        bool IsOllama)
    {
        _pid = Pid;
        _name = Name;
        _cpuOrEngineText = CpuOrEngineText;
        _memoryOrVramText = MemoryOrVramText;
        _tag = Tag;
        _isOllama = IsOllama;
    }

    public void UpdateFrom(ProcessRowDisplay next)
    {
        SetProperty(ref _pid, next.Pid, nameof(Pid));
        SetProperty(ref _name, next.Name, nameof(Name));
        SetProperty(ref _cpuOrEngineText, next.CpuOrEngineText, nameof(CpuOrEngineText));
        SetProperty(ref _memoryOrVramText, next.MemoryOrVramText, nameof(MemoryOrVramText));
        SetProperty(ref _tag, next.Tag, nameof(Tag));
        SetProperty(ref _isOllama, next.IsOllama, nameof(IsOllama));
    }
}

public sealed class ModelPlacementRowDisplay : ObservableObject
{
    private string _modelName;
    public string ModelName => _modelName;
    private string _loadState;
    public string LoadState => _loadState;
    private string _summary;
    public string Summary => _summary;
    private string _paramsAndArch;
    public string ParamsAndArch => _paramsAndArch;
    private string _quantization;
    public string Quantization => _quantization;
    private string _modelSizeText;
    public string ModelSizeText => _modelSizeText;
    private string _gpuMemoryText;
    public string GpuMemoryText => _gpuMemoryText;
    private string _cpuEstText;
    public string CpuEstText => _cpuEstText;
    private string _vramRatioText;
    public string VramRatioText => _vramRatioText;
    private string _layerOffloadText;
    public string LayerOffloadText => _layerOffloadText;
    private string _contextText;
    public string ContextText => _contextText;
    private string _kvCacheText;
    public string KvCacheText => _kvCacheText;
    private string _provenanceNote;
    public string ProvenanceNote => _provenanceNote;

    public ModelPlacementRowDisplay(
        string ModelName,
        string LoadState,
        string Summary,
        string ParamsAndArch,
        string Quantization,
        string ModelSizeText,
        string GpuMemoryText,
        string CpuEstText,
        string VramRatioText,
        string LayerOffloadText,
        string ContextText,
        string KvCacheText,
        string ProvenanceNote)
    {
        _modelName = ModelName;
        _loadState = LoadState;
        _summary = Summary;
        _paramsAndArch = ParamsAndArch;
        _quantization = Quantization;
        _modelSizeText = ModelSizeText;
        _gpuMemoryText = GpuMemoryText;
        _cpuEstText = CpuEstText;
        _vramRatioText = VramRatioText;
        _layerOffloadText = LayerOffloadText;
        _contextText = ContextText;
        _kvCacheText = KvCacheText;
        _provenanceNote = ProvenanceNote;
    }

    public void UpdateFrom(ModelPlacementRowDisplay next)
    {
        SetProperty(ref _modelName, next.ModelName, nameof(ModelName));
        SetProperty(ref _loadState, next.LoadState, nameof(LoadState));
        SetProperty(ref _summary, next.Summary, nameof(Summary));
        SetProperty(ref _paramsAndArch, next.ParamsAndArch, nameof(ParamsAndArch));
        SetProperty(ref _quantization, next.Quantization, nameof(Quantization));
        SetProperty(ref _modelSizeText, next.ModelSizeText, nameof(ModelSizeText));
        SetProperty(ref _gpuMemoryText, next.GpuMemoryText, nameof(GpuMemoryText));
        SetProperty(ref _cpuEstText, next.CpuEstText, nameof(CpuEstText));
        SetProperty(ref _vramRatioText, next.VramRatioText, nameof(VramRatioText));
        SetProperty(ref _layerOffloadText, next.LayerOffloadText, nameof(LayerOffloadText));
        SetProperty(ref _contextText, next.ContextText, nameof(ContextText));
        SetProperty(ref _kvCacheText, next.KvCacheText, nameof(KvCacheText));
        SetProperty(ref _provenanceNote, next.ProvenanceNote, nameof(ProvenanceNote));
    }
}

public sealed class ActiveRequestRowDisplay : ObservableObject
{
    private string _requestId;
    public string RequestId => _requestId;
    private string _modelName;
    public string ModelName => _modelName;
    private string _state;
    public string State => _state;
    private string _currentTokSec;
    public string CurrentTokSec => _currentTokSec;
    private string _avgTokSec;
    public string AvgTokSec => _avgTokSec;
    private string _maxTokSec;
    public string MaxTokSec => _maxTokSec;
    private string _promptTokSec;
    public string PromptTokSec => _promptTokSec;
    private string _tokensText;
    public string TokensText => _tokensText;
    private string _ttftText;
    public string TtftText => _ttftText;
    private string _firstVisibleText;
    public string FirstVisibleText => _firstVisibleText;
    private string _loadDurationText;
    public string LoadDurationText => _loadDurationText;
    private string _totalDurationText;
    public string TotalDurationText => _totalDurationText;
    private string _reliabilityTag;
    public string ReliabilityTag => _reliabilityTag;

    public ActiveRequestRowDisplay(
        string RequestId,
        string ModelName,
        string State,
        string CurrentTokSec,
        string AvgTokSec,
        string MaxTokSec,
        string PromptTokSec,
        string TokensText,
        string TtftText,
        string FirstVisibleText,
        string LoadDurationText,
        string TotalDurationText,
        string ReliabilityTag)
    {
        _requestId = RequestId;
        _modelName = ModelName;
        _state = State;
        _currentTokSec = CurrentTokSec;
        _avgTokSec = AvgTokSec;
        _maxTokSec = MaxTokSec;
        _promptTokSec = PromptTokSec;
        _tokensText = TokensText;
        _ttftText = TtftText;
        _firstVisibleText = FirstVisibleText;
        _loadDurationText = LoadDurationText;
        _totalDurationText = TotalDurationText;
        _reliabilityTag = ReliabilityTag;
    }

    public void UpdateFrom(ActiveRequestRowDisplay next)
    {
        SetProperty(ref _requestId, next.RequestId, nameof(RequestId));
        SetProperty(ref _modelName, next.ModelName, nameof(ModelName));
        SetProperty(ref _state, next.State, nameof(State));
        SetProperty(ref _currentTokSec, next.CurrentTokSec, nameof(CurrentTokSec));
        SetProperty(ref _avgTokSec, next.AvgTokSec, nameof(AvgTokSec));
        SetProperty(ref _maxTokSec, next.MaxTokSec, nameof(MaxTokSec));
        SetProperty(ref _promptTokSec, next.PromptTokSec, nameof(PromptTokSec));
        SetProperty(ref _tokensText, next.TokensText, nameof(TokensText));
        SetProperty(ref _ttftText, next.TtftText, nameof(TtftText));
        SetProperty(ref _firstVisibleText, next.FirstVisibleText, nameof(FirstVisibleText));
        SetProperty(ref _loadDurationText, next.LoadDurationText, nameof(LoadDurationText));
        SetProperty(ref _totalDurationText, next.TotalDurationText, nameof(TotalDurationText));
        SetProperty(ref _reliabilityTag, next.ReliabilityTag, nameof(ReliabilityTag));
    }
}

public sealed record HistoryRowDisplay(
    string RequestId,
    string ModelName,
    string FinalState,
    string StartedLocal,
    string InputTokens,
    string OutputTokens,
    string AvgTokSec,
    string PromptTokSec,
    string TtftMs,
    string FirstVisibleMs,
    string TotalMs,
    string ErrorText);

public static class MetricFormatHelpers
{
    public static string FormatBytes(long bytes)
    {
        if (bytes >= 1024L * 1024 * 1024)
        {
            return $"{bytes / (1024.0 * 1024.0 * 1024.0):F2} GB";
        }
        if (bytes >= 1024L * 1024)
        {
            return $"{bytes / (1024.0 * 1024.0):F1} MB";
        }
        if (bytes >= 1024L)
        {
            return $"{bytes / 1024.0:F1} KB";
        }
        return $"{bytes} B";
    }

    public static string FormatMetricBytes(MetricValue<long> m) =>
        m.IsAvailable ? FormatBytes(m.Value) : "Unavailable";

    public static string FormatMetricDouble(MetricValue<double> m, string fmt = "F1") =>
        m.IsAvailable ? (string.IsNullOrEmpty(m.Unit) ? m.Value.ToString(fmt) : $"{m.Value.ToString(fmt)} {m.Unit}") : "Unavailable";

    public static string FormatMetricInt(MetricValue<int> m) =>
        m.IsAvailable ? (string.IsNullOrEmpty(m.Unit) ? m.Value.ToString() : $"{m.Value} {m.Unit}") : "Unavailable";

    public static string BuildTooltip<T>(MetricValue<T> m) =>
        $"{m.Reliability} | Source: {m.Source} | Target: {m.Target}" +
        (string.IsNullOrEmpty(m.Note) ? "" : $"\n{m.Note}");
}
