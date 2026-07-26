namespace Orbit.Security;

/// <summary>Well-known secret keys. Values are never hardcoded anywhere in source.</summary>
public static class CredentialKeys
{
    public const string PriceEmpireApiKey = "PriceEmpire.ApiKey";
    public const string CSFloatApiKey = "CSFloat.ApiKey";
    public const string WaxpeerApiKey = "Waxpeer.ApiKey";
    public const string SkinportApiKey = "Skinport.ApiKey";
    public const string CsMarketApiKey = "CsMarketApi.ApiKey";
    public const string DiscordBotToken = "Discord.BotToken";
    // The webhook URL is a bearer credential (anyone holding it can post to / delete the channel),
    // so it lives in the encrypted vault alongside the bot token — never in the plaintext settings.
    public const string DiscordWebhookUrl = "Discord.WebhookUrl";
}
