namespace Burrito.Installer;

// Persist positive evidence only. The old "not ready" flag did not distinguish
// an absent driver from another application's broken installation.
public static class Ownership
{
    public static bool CanResume(InstallRecord record,long currentBoot) =>
        record.Channel==Product.Edition && record.UninstallPending && record.PendingBoot>0 &&
        currentBoot-record.PendingBoot>=5000 && record.PendingDriverRemovals.Any(n=>n is "ViGEmBus" or "HidHide");

    public static bool RecordNewProduct(InstallRecord record,DriverState before,DriverState after)
    {
        if(before.Name!=after.Name || before.HasResidue || !Eligible(record,after.Name) ||
           after.Products.Count!=1 || !Guid.TryParse(after.Products[0],out var id) || id==Guid.Empty)return false;
        record.OwnedDriverProducts[after.Name]=id.ToString("B");
        return true;
    }

    private static bool Eligible(InstallRecord record,string name) =>
        record.Channel==Product.Edition && record.OwnershipRecorded && !record.Portable &&
        (name=="ViGEmBus"||name=="HidHide") &&
        record.DriversPreviouslyPresent.TryGetValue(name,out bool present) && !present;

    public static bool OwnedProduct(InstallRecord record,DriverState state) =>
        Eligible(record,state.Name) && state.Products.Count==1 && state.InfPackages.Count<=1 &&
        record.OwnedDriverProducts.TryGetValue(state.Name,out string? receipt) &&
        Guid.TryParse(receipt,out var expected) && expected!=Guid.Empty &&
        Guid.TryParse(state.Products[0],out var actual) && actual==expected;

    public static bool MayRemove(InstallRecord record,DriverState state,bool includeShared,bool otherInstall,bool sharedSettings,bool keepAll) =>
        state.HasResidue && !keepAll && !otherInstall && (includeShared || !sharedSettings && OwnedProduct(record,state));

    public static bool SessionBelongsHere(string json,string own)
    {
        using var document=System.Text.Json.JsonDocument.Parse(json);
        return !string.IsNullOrWhiteSpace(own) && document.RootElement.TryGetProperty("AppliedWhitelist",out var white) &&
               white.ValueKind==System.Text.Json.JsonValueKind.Array &&
               white.EnumerateArray().Any(item=>item.ValueKind==System.Text.Json.JsonValueKind.String &&
                    string.Equals(item.GetString(),own,StringComparison.OrdinalIgnoreCase));
    }
}