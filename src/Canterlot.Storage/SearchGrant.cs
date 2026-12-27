namespace Canterlot.Storage;

// A proof binds a successful fixed query to the specific local profile, provider origin and
// credential. Both the proof and the dedicated Brave key live in Windows Credential Manager.
// No secret, verifier, page contents or user query enters configuration/history via this store.
public sealed partial class StudioStore
{
    string SearchSlot(PonyProfile p,string suffix) =>
        "CanterlotStudio:Search1:"+Disk.Hash(Catalog.Validate(p).Id+"\n"+Catalog.Endpoint(p.Endpoint))+"."+suffix;
    public string? ReadSearchKey(PonyProfile p) => vault.Read(SearchSlot(p,"brave"));
    static bool ValidSearchProvider(string provider)=>provider is "deepseek" or "brave" or "openai" or "anthropic" or "xai" or "openrouter";
    static string Proof(PonyProfile p,string provider,string key)=>provider+":"+Disk.Hash(key+(provider is "brave" or "deepseek"?"":"\n"+p.Model));
    public bool SearchVerified(PonyProfile p,string provider,string? key) {
        if(!ValidSearchProvider(provider)||string.IsNullOrEmpty(key))return false;
        return vault.Read(SearchSlot(p,"grant"))==Proof(p,provider,key);
    }
    public void ConfirmSearch(PonyProfile p,string provider,string key) {
        if(!ValidSearchProvider(provider) || string.IsNullOrWhiteSpace(key) || key.Length>1280 || key.Any(char.IsControl))
            throw new ArgumentException("Проверьте настройки веб-поиска.");
        using var guard=Lock();
        if(provider=="brave"){
            var slot=SearchSlot(p,"brave");vault.Write(slot,key);
            if(vault.Read(slot)!=key)throw new IOException("Windows не подтвердил сохранение ключа поиска.");
        }
        var grant=SearchSlot(p,"grant");var proof=Proof(p,provider,key);
        vault.Write(grant,proof);if(vault.Read(grant)!=proof)throw new IOException("Windows не подтвердил сохранение проверки.");
    }
    public void ForgetSearch(PonyProfile p,string provider,bool deleteKey=true) {
        if(!ValidSearchProvider(provider))throw new ArgumentException("Неизвестный поиск.");
        using var guard=Lock();
        var grant=SearchSlot(p,"grant");
        if(vault.Read(grant)?.StartsWith(provider+":",StringComparison.Ordinal)==true)vault.Delete(grant);
        if(provider=="brave" && deleteKey)vault.Delete(SearchSlot(p,"brave"));
    }
}
