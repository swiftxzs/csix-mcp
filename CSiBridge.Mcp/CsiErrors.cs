namespace CSiBridge.Mcp;

/// <summary>
/// Formal error taxonomy for deterministic AI recovery.
/// </summary>
public enum CsiErrorCode
{
    INTERNAL_ERROR,
    CONNECTION_LOST,
    MODEL_CHANGED,
    UNIT_MISMATCH,
    MODEL_LOCKED,
    API_UNSUPPORTED,
    ANALYSIS_FAILED,
    OPERATION_TIMEOUT,
    VERIFICATION_FAILED,
    RECOVERY_FAILED,
    PERMISSION_DENIED,
    DUPLICATE_OPERATION,
    INVALID_ARGUMENT
}

public sealed class CsiError : Exception
{
    public CsiErrorCode Code { get; }
    public string RecoveryHint { get; }

    public CsiError(string message, CsiErrorCode code = CsiErrorCode.INTERNAL_ERROR, string? recoveryHint = null)
        : base(message)
    {
        Code = code;
        RecoveryHint = recoveryHint ?? DefaultHint(code);
    }

    private static string DefaultHint(CsiErrorCode code) => code switch
    {
        CsiErrorCode.CONNECTION_LOST => "Call connect(mode='attach') or switch_target to reconnect and refresh state.",
        CsiErrorCode.MODEL_CHANGED => "Active model changed; inspect status/bridge_summary and pass rebind=true if intentional.",
        CsiErrorCode.UNIT_MISMATCH => "Inspect status().present_units and call set_units before retrying.",
        CsiErrorCode.MODEL_LOCKED => "Call set_model_locked(locked=false) before mutating the model (note: deletes analysis results).",
        CsiErrorCode.API_UNSUPPORTED => "Use search_api/api_doc to verify the method exists on this CSiBridge version.",
        CsiErrorCode.ANALYSIS_FAILED => "Inspect case status and solver diagnostics before extracting results.",
        CsiErrorCode.OPERATION_TIMEOUT => "Check if CSiBridge is showing a modal dialog or still running; inspect status before retrying.",
        CsiErrorCode.VERIFICATION_FAILED => "Stop and inspect audit_model / bridge_summary before continuing.",
        CsiErrorCode.RECOVERY_FAILED => "Escalate to manual recovery in CSiBridge GUI or open a saved .bdb checkpoint.",
        CsiErrorCode.PERMISSION_DENIED => "Server is running in --read-only or restricted --profile/--toolsets mode.",
        CsiErrorCode.DUPLICATE_OPERATION => "This operation_id was already executed; inspect previous result or use a new operation_id.",
        _ => "Check tool arguments and CSiBridge connection state via health()."
    };
}
