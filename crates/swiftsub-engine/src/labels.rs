//! Static display labels migrated out of `swiftsub-app/src/ui.rs` to eliminate
//! the legacy `app -> ui` reverse dependency.

/// Human-friendly Chinese label for a built-in rule set ID.
pub fn rule_set_label(id: &str) -> String {
    let label = match id {
        "category-ads-all" => "广告拦截（全）",
        "private" => "私有域名",
        "private-ip" => "私有 IP",
        "geolocation-cn" => "国内域名",
        "cn-ip" => "国内 IP",
        "geolocation-!cn" => "非中国大陆域名",
        "openai" => "OpenAI",
        "anthropic" => "Anthropic",
        "category-ai-chat-!cn" => "AI 聊天（非中国）",
        "google" => "Google",
        "google-ip" => "Google IP",
        "youtube" => "YouTube",
        "telegram" => "Telegram",
        "telegram-ip" => "Telegram IP",
        "github" => "GitHub",
        "microsoft" => "Microsoft",
        "apple" => "Apple",
        "netflix" => "Netflix",
        "netflix-ip" => "Netflix IP",
        "spotify" => "Spotify",
        "discord" => "Discord",
        "twitter" => "X (Twitter)",
        "disney" => "Disney+",
        "tiktok" => "TikTok",
        "facebook" => "Facebook",
        "instagram" => "Instagram",
        "steam" => "Steam",
        "steam-ip" => "Steam IP",
        "paypal" => "PayPal",
        _ => return id.to_string(),
    };
    label.to_string()
}

/// Grouping category label for built-in policy group modules.
pub fn workspace_category(module_id: &str) -> &'static str {
    match module_id {
        "select" | "auto" | "final" => "基础出口",
        "ai" | "openai" | "claude" | "gemini" => "AI 与开发",
        "youtube" | "netflix" | "spotify" | "disney" | "tiktok" | "bili" | "bahamut" | "emby" => {
            "流媒体"
        }
        "telegram" | "discord" | "twitter" | "facebook" | "instagram" => "社交与通讯",
        "google" | "github" | "microsoft" | "apple" | "paypal" => "常用国际服务",
        "steam" | "epicgames" | "playstation" | "xbox" | "nintendo" => "游戏",
        _ => "其他服务",
    }
}
