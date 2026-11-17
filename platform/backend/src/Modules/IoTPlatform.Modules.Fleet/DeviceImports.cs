using System.Text.Json;

namespace IoTPlatform.Modules.Fleet;

public sealed record DeviceImportInput(string Name, string ExternalId, Guid? ProductProfileId = null, string? ParentExternalId = null,
    string Kind = "Device", string ConnectionMode = "Auto", JsonElement? TransportConfig = null, JsonElement? DeviceConfig = null);
public sealed record DeviceImportItem(int RowNumber, DeviceImportInput Input, string Status, Guid DeviceId,
    string? ErrorCode = null, string? Message = null, string? ProtectedCredential = null, bool CredentialExported = false, int Attempt = 0);
public sealed record DeviceImportSummary(int Total, int Ready, int Created, int Active, int Invalid, int Failed, int NeedsAttention);
public sealed record DeviceImportBatch(string FileName, string OwnerSubject, string RequestHash, Guid DefaultProductProfileId,
    bool PrepareAccess, IReadOnlyList<DeviceImportItem> Rows, DateTimeOffset CreatedAt, DeviceImportSummary Summary)
{
    public DeviceImportBatch Recount() => this with
    {
        Summary = new(Rows.Count, Rows.Count(r => r.Status == "Ready"), Rows.Count(r => r.Status == "Created"),
        Rows.Count(r => r.Status == "Active"), Rows.Count(r => r.Status == "Invalid"), Rows.Count(r => r.Status == "Failed"), Rows.Count(r => r.Status == "NeedsAttention"))
    };
}
