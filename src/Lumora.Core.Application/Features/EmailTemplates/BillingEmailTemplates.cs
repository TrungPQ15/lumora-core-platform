namespace Lumora.Core.Application.Features.EmailTemplates;

/// <summary>
/// Billing emails (2026-12-06): what the subscriber hears when a plan starts, is renewed, upgraded, changed, cancelled,
/// granted by an admin, about to end or ended, and when a renewal payment fails. Sent by <c>BillingNotifier</c> and the
/// <c>billing.send-reminders</c> job; workspaces edit them like every other template.
/// </summary>
public static class BillingEmailTemplates
{
    public const string PlanActivated = "billing.plan_activated";
    public const string PlanRenewed = "billing.plan_renewed";
    public const string PlanUpgraded = "billing.plan_upgraded";
    public const string PlanChangeScheduled = "billing.plan_change_scheduled";
    public const string PlanCanceled = "billing.plan_canceled";
    public const string PaymentFailed = "billing.payment_failed";
    public const string PlanGranted = "billing.plan_granted";
    public const string ExpiringSoon = "billing.expiring_soon";
    public const string PlanExpired = "billing.plan_expired";

    private static readonly EmailTemplateVariable Name = new("recipient_name", true, false, "Lan");
    private static readonly EmailTemplateVariable Workspace = new("workspace_name", true, false, "Bike Rental Co");
    private static readonly EmailTemplateVariable Tier = new("tier", true, true, "Pro");
    private static readonly EmailTemplateVariable PreviousTier = new("previous_tier", true, false, "Pro");
    private static readonly EmailTemplateVariable ExpiresAt = new("expires_at", true, false, "2027-01-06 16:59 UTC");
    private static readonly EmailTemplateVariable EffectiveAt = new("effective_at", true, false, "2027-01-06 16:59 UTC");
    private static readonly EmailTemplateVariable BillingUrl = new("billing_url", true, false, "https://app.example.test/billing");

    private static readonly Dictionary<string, string> Greeting = new()
    {
        ["en"] = "Hi {{recipient_name}},",
        ["vi"] = "Chào {{recipient_name}},",
        ["ja"] = "{{recipient_name}} 様",
        ["ko"] = "{{recipient_name}}님, 안녕하세요.",
        ["zh"] = "{{recipient_name}}，您好："
    };

    private static EmailTemplateText Text(string language, string subject, string preheader, string body, string button,
        string? note = null) =>
        new(subject, preheader,
            "<h1>" + subject + "</h1>\n<p>" + Greeting[language] + "</p>\n<p>" + body + "</p>\n" +
            "<p><a class=\"button\" href=\"{{billing_url}}\">" + button + "</a></p>" +
            (note is null ? "" : "\n<p class=\"muted\">" + note + "</p>"));

    public static readonly EmailTemplateDefinition Activated = new(PlanActivated, "Plan activated",
        [Name, Workspace, Tier, ExpiresAt, BillingUrl],
        new Dictionary<string, EmailTemplateText>
        {
            ["en"] = Text("en", "Your {{tier}} plan is active", "Thank you for subscribing to {{workspace_name}}.",
                "Your <strong>{{tier}}</strong> plan in <strong>{{workspace_name}}</strong> is active until {{expires_at}}.",
                "View your plan", "You can see your payments and change plans at any time on the Billing page."),
            ["vi"] = Text("vi", "Gói {{tier}} của bạn đã được kích hoạt", "Cảm ơn bạn đã đăng ký {{workspace_name}}.",
                "Gói <strong>{{tier}}</strong> của bạn tại <strong>{{workspace_name}}</strong> đã được kích hoạt, dùng được đến {{expires_at}}.",
                "Xem gói của bạn", "Bạn có thể xem các lần thanh toán và đổi gói bất cứ lúc nào ở trang Thanh toán."),
            ["ja"] = Text("ja", "{{tier}} プランが有効になりました", "{{workspace_name}} にご登録いただきありがとうございます。",
                "<strong>{{workspace_name}}</strong> の <strong>{{tier}}</strong> プランが有効になりました。有効期限は {{expires_at}} です。",
                "プランを見る", "お支払いの確認やプランの変更は、いつでも「お支払い」ページから行えます。"),
            ["ko"] = Text("ko", "{{tier}} 요금제가 활성화되었습니다", "{{workspace_name}}을(를) 구독해 주셔서 감사합니다.",
                "<strong>{{workspace_name}}</strong>의 <strong>{{tier}}</strong> 요금제가 활성화되었으며 {{expires_at}}까지 사용할 수 있습니다.",
                "요금제 보기", "결제 내역 확인과 요금제 변경은 언제든지 결제 페이지에서 할 수 있습니다."),
            ["zh"] = Text("zh", "您的 {{tier}} 套餐已开通", "感谢您订阅 {{workspace_name}}。",
                "您在 <strong>{{workspace_name}}</strong> 的 <strong>{{tier}}</strong> 套餐已开通，有效期至 {{expires_at}}。",
                "查看套餐", "您可以随时在“付款”页面查看付款记录或更换套餐。")
        });

    public static readonly EmailTemplateDefinition Renewed = new(PlanRenewed, "Plan renewed",
        [Name, Workspace, Tier, ExpiresAt, BillingUrl],
        new Dictionary<string, EmailTemplateText>
        {
            ["en"] = Text("en", "Your {{tier}} plan is renewed", "Your plan now runs until {{expires_at}}.",
                "Your <strong>{{tier}}</strong> plan in <strong>{{workspace_name}}</strong> is renewed until {{expires_at}}. Thank you for staying with us.",
                "View your plan"),
            ["vi"] = Text("vi", "Đã gia hạn gói {{tier}}", "Gói của bạn dùng được đến {{expires_at}}.",
                "Gói <strong>{{tier}}</strong> của bạn tại <strong>{{workspace_name}}</strong> đã được gia hạn đến {{expires_at}}. Cảm ơn bạn đã tiếp tục đồng hành.",
                "Xem gói của bạn"),
            ["ja"] = Text("ja", "{{tier}} プランを更新しました", "有効期限は {{expires_at}} になりました。",
                "<strong>{{workspace_name}}</strong> の <strong>{{tier}}</strong> プランを {{expires_at}} まで更新しました。引き続きご利用いただきありがとうございます。",
                "プランを見る"),
            ["ko"] = Text("ko", "{{tier}} 요금제가 갱신되었습니다", "이제 {{expires_at}}까지 사용할 수 있습니다.",
                "<strong>{{workspace_name}}</strong>의 <strong>{{tier}}</strong> 요금제가 {{expires_at}}까지 갱신되었습니다. 계속 이용해 주셔서 감사합니다.",
                "요금제 보기"),
            ["zh"] = Text("zh", "您的 {{tier}} 套餐已续期", "您的套餐现已有效至 {{expires_at}}。",
                "您在 <strong>{{workspace_name}}</strong> 的 <strong>{{tier}}</strong> 套餐已续期至 {{expires_at}}。感谢您的持续支持。",
                "查看套餐")
        });

    public static readonly EmailTemplateDefinition Upgraded = new(PlanUpgraded, "Plan upgraded",
        [Name, Workspace, Tier, PreviousTier, ExpiresAt, BillingUrl],
        new Dictionary<string, EmailTemplateText>
        {
            ["en"] = Text("en", "You're now on the {{tier}} plan", "The upgrade applies now.",
                "Your account in <strong>{{workspace_name}}</strong> moved from {{previous_tier}} to <strong>{{tier}}</strong>, starting now. The plan runs until {{expires_at}}.",
                "View your plan"),
            ["vi"] = Text("vi", "Bạn đã nâng lên gói {{tier}}", "Gói mới có hiệu lực ngay.",
                "Tài khoản của bạn tại <strong>{{workspace_name}}</strong> đã chuyển từ gói {{previous_tier}} lên gói <strong>{{tier}}</strong>, có hiệu lực ngay. Gói dùng được đến {{expires_at}}.",
                "Xem gói của bạn"),
            ["ja"] = Text("ja", "{{tier}} プランにアップグレードしました", "新しいプランはすぐに有効です。",
                "<strong>{{workspace_name}}</strong> のアカウントは {{previous_tier}} から <strong>{{tier}}</strong> に変更され、すぐに有効になりました。有効期限は {{expires_at}} です。",
                "プランを見る"),
            ["ko"] = Text("ko", "{{tier}} 요금제로 업그레이드되었습니다", "새 요금제가 바로 적용됩니다.",
                "<strong>{{workspace_name}}</strong>의 계정이 {{previous_tier}}에서 <strong>{{tier}}</strong>(으)로 바로 변경되었습니다. {{expires_at}}까지 사용할 수 있습니다.",
                "요금제 보기"),
            ["zh"] = Text("zh", "您已升级到 {{tier}} 套餐", "新套餐立即生效。",
                "您在 <strong>{{workspace_name}}</strong> 的账号已从 {{previous_tier}} 升级到 <strong>{{tier}}</strong>，立即生效，有效期至 {{expires_at}}。",
                "查看套餐")
        });

    public static readonly EmailTemplateDefinition ChangeScheduled = new(PlanChangeScheduled, "Plan change scheduled",
        [Name, Workspace, Tier, PreviousTier, EffectiveAt, BillingUrl],
        new Dictionary<string, EmailTemplateText>
        {
            ["en"] = Text("en", "Your {{tier}} plan starts on {{effective_at}}", "Nothing changes before then.",
                "You keep the {{previous_tier}} plan in <strong>{{workspace_name}}</strong> until {{effective_at}}; then your account moves to <strong>{{tier}}</strong>.",
                "View your plan"),
            ["vi"] = Text("vi", "Gói {{tier}} sẽ bắt đầu từ {{effective_at}}", "Trước thời điểm đó mọi thứ giữ nguyên.",
                "Bạn vẫn dùng gói {{previous_tier}} tại <strong>{{workspace_name}}</strong> đến {{effective_at}}; sau đó tài khoản chuyển sang gói <strong>{{tier}}</strong>.",
                "Xem gói của bạn"),
            ["ja"] = Text("ja", "{{tier}} プランは {{effective_at}} から始まります", "それまでは何も変わりません。",
                "<strong>{{workspace_name}}</strong> では {{effective_at}} まで {{previous_tier}} プランをご利用いただけます。その後 <strong>{{tier}}</strong> に切り替わります。",
                "プランを見る"),
            ["ko"] = Text("ko", "{{tier}} 요금제는 {{effective_at}}부터 시작됩니다", "그 전까지는 변경 사항이 없습니다.",
                "<strong>{{workspace_name}}</strong>에서 {{effective_at}}까지 {{previous_tier}} 요금제를 계속 사용하며, 그 후 <strong>{{tier}}</strong>(으)로 변경됩니다.",
                "요금제 보기"),
            ["zh"] = Text("zh", "您的 {{tier}} 套餐将于 {{effective_at}} 开始", "在此之前一切不变。",
                "在 {{effective_at}} 之前，您在 <strong>{{workspace_name}}</strong> 仍使用 {{previous_tier}} 套餐；之后账号将切换为 <strong>{{tier}}</strong>。",
                "查看套餐")
        });

    public static readonly EmailTemplateDefinition Canceled = new(PlanCanceled, "Plan cancelled",
        [Name, Workspace, Tier, ExpiresAt, BillingUrl],
        new Dictionary<string, EmailTemplateText>
        {
            ["en"] = Text("en", "Your {{tier}} plan ends on {{expires_at}}", "You keep full access until then.",
                "You turned off renewal of the <strong>{{tier}}</strong> plan in <strong>{{workspace_name}}</strong>. You keep full access until {{expires_at}}; after that your account moves to Free.",
                "View your plan", "Changed your mind? You can turn renewal back on before that date."),
            ["vi"] = Text("vi", "Gói {{tier}} sẽ kết thúc vào {{expires_at}}", "Bạn vẫn dùng đầy đủ đến thời điểm đó.",
                "Bạn đã tắt gia hạn gói <strong>{{tier}}</strong> tại <strong>{{workspace_name}}</strong>. Bạn vẫn dùng đầy đủ đến {{expires_at}}; sau đó tài khoản về gói Free.",
                "Xem gói của bạn", "Đổi ý? Bạn có thể bật lại gia hạn trước ngày đó."),
            ["ja"] = Text("ja", "{{tier}} プランは {{expires_at}} に終了します", "それまではすべての機能を使えます。",
                "<strong>{{workspace_name}}</strong> の <strong>{{tier}}</strong> プランの自動更新を停止しました。{{expires_at}} まではすべて利用でき、その後は Free になります。",
                "プランを見る", "気が変わった場合は、その日までに自動更新を再開できます。"),
            ["ko"] = Text("ko", "{{tier}} 요금제가 {{expires_at}}에 종료됩니다", "그때까지는 모든 기능을 사용할 수 있습니다.",
                "<strong>{{workspace_name}}</strong>의 <strong>{{tier}}</strong> 요금제 자동 갱신을 해지했습니다. {{expires_at}}까지 모두 사용할 수 있으며 그 후 Free로 바뀝니다.",
                "요금제 보기", "마음이 바뀌셨나요? 그 날짜 전까지 갱신을 다시 켤 수 있습니다."),
            ["zh"] = Text("zh", "您的 {{tier}} 套餐将于 {{expires_at}} 结束", "在此之前您仍可使用全部功能。",
                "您已关闭 <strong>{{workspace_name}}</strong> 的 <strong>{{tier}}</strong> 套餐自动续期。{{expires_at}} 之前仍可使用全部功能，之后账号将转为 Free。",
                "查看套餐", "改变主意了？在该日期前可以重新开启续期。")
        });

    public static readonly EmailTemplateDefinition PaymentFailedEmail = new(PaymentFailed, "Renewal payment failed",
        [Name, Workspace, Tier, BillingUrl],
        new Dictionary<string, EmailTemplateText>
        {
            ["en"] = Text("en", "We couldn't renew your {{tier}} plan", "Update your payment method to keep your plan.",
                "The renewal payment for your <strong>{{tier}}</strong> plan in <strong>{{workspace_name}}</strong> did not go through. Update your payment method so your plan is not interrupted.",
                "Update payment"),
            ["vi"] = Text("vi", "Chưa thanh toán được gói {{tier}}", "Cập nhật phương thức thanh toán để giữ gói.",
                "Lần thanh toán gia hạn gói <strong>{{tier}}</strong> tại <strong>{{workspace_name}}</strong> không thành công. Hãy cập nhật phương thức thanh toán để gói không bị gián đoạn.",
                "Cập nhật thanh toán"),
            ["ja"] = Text("ja", "{{tier}} プランを更新できませんでした", "プランを継続するにはお支払い方法を更新してください。",
                "<strong>{{workspace_name}}</strong> の <strong>{{tier}}</strong> プランの更新料金をお支払いいただけませんでした。中断を防ぐため、お支払い方法を更新してください。",
                "お支払いを更新"),
            ["ko"] = Text("ko", "{{tier}} 요금제를 갱신하지 못했습니다", "요금제를 유지하려면 결제 수단을 업데이트하세요.",
                "<strong>{{workspace_name}}</strong>의 <strong>{{tier}}</strong> 요금제 갱신 결제가 실패했습니다. 중단되지 않도록 결제 수단을 업데이트하세요.",
                "결제 업데이트"),
            ["zh"] = Text("zh", "未能续期您的 {{tier}} 套餐", "请更新付款方式以保留套餐。",
                "您在 <strong>{{workspace_name}}</strong> 的 <strong>{{tier}}</strong> 套餐续期付款未成功。请更新付款方式，以免套餐中断。",
                "更新付款方式")
        });

    public static readonly EmailTemplateDefinition Granted = new(PlanGranted, "Plan set by an admin",
        [Name, Workspace, Tier, ExpiresAt, BillingUrl],
        new Dictionary<string, EmailTemplateText>
        {
            ["en"] = Text("en", "Your plan was updated: {{tier}}", "An admin of {{workspace_name}} changed your plan.",
                "An admin of <strong>{{workspace_name}}</strong> set your account to the <strong>{{tier}}</strong> plan, active until {{expires_at}}.",
                "View your plan"),
            ["vi"] = Text("vi", "Gói của bạn đã được cập nhật: {{tier}}", "Quản trị viên của {{workspace_name}} đã đổi gói của bạn.",
                "Quản trị viên của <strong>{{workspace_name}}</strong> đã đặt gói <strong>{{tier}}</strong> cho tài khoản của bạn, dùng được đến {{expires_at}}.",
                "Xem gói của bạn"),
            ["ja"] = Text("ja", "プランが更新されました: {{tier}}", "{{workspace_name}} の管理者がプランを変更しました。",
                "<strong>{{workspace_name}}</strong> の管理者があなたのアカウントを <strong>{{tier}}</strong> プランに設定しました。有効期限は {{expires_at}} です。",
                "プランを見る"),
            ["ko"] = Text("ko", "요금제가 변경되었습니다: {{tier}}", "{{workspace_name}} 관리자가 요금제를 변경했습니다.",
                "<strong>{{workspace_name}}</strong> 관리자가 계정을 <strong>{{tier}}</strong> 요금제로 설정했습니다. {{expires_at}}까지 사용할 수 있습니다.",
                "요금제 보기"),
            ["zh"] = Text("zh", "您的套餐已更新：{{tier}}", "{{workspace_name}} 的管理员更改了您的套餐。",
                "<strong>{{workspace_name}}</strong> 的管理员已将您的账号设为 <strong>{{tier}}</strong> 套餐，有效期至 {{expires_at}}。",
                "查看套餐")
        });

    public static readonly EmailTemplateDefinition Expiring = new(ExpiringSoon, "Plan ending soon",
        [Name, Workspace, Tier, ExpiresAt, BillingUrl],
        new Dictionary<string, EmailTemplateText>
        {
            ["en"] = Text("en", "Your {{tier}} plan ends soon", "Renew before {{expires_at}} to keep your plan.",
                "Your <strong>{{tier}}</strong> plan in <strong>{{workspace_name}}</strong> ends on {{expires_at}}. Renew before then so nothing is interrupted.",
                "Renew now"),
            ["vi"] = Text("vi", "Gói {{tier}} sắp hết hạn", "Gia hạn trước {{expires_at}} để giữ gói.",
                "Gói <strong>{{tier}}</strong> của bạn tại <strong>{{workspace_name}}</strong> sẽ hết hạn vào {{expires_at}}. Gia hạn trước thời điểm này để không bị gián đoạn.",
                "Gia hạn ngay"),
            ["ja"] = Text("ja", "{{tier}} プランの期限が近づいています", "{{expires_at}} までに更新してください。",
                "<strong>{{workspace_name}}</strong> の <strong>{{tier}}</strong> プランは {{expires_at}} に終了します。中断しないよう、それまでに更新してください。",
                "今すぐ更新"),
            ["ko"] = Text("ko", "{{tier}} 요금제가 곧 만료됩니다", "{{expires_at}} 전에 갱신하세요.",
                "<strong>{{workspace_name}}</strong>의 <strong>{{tier}}</strong> 요금제가 {{expires_at}}에 만료됩니다. 중단되지 않도록 그 전에 갱신하세요.",
                "지금 갱신"),
            ["zh"] = Text("zh", "您的 {{tier}} 套餐即将到期", "请在 {{expires_at}} 前续期。",
                "您在 <strong>{{workspace_name}}</strong> 的 <strong>{{tier}}</strong> 套餐将于 {{expires_at}} 到期。请在此之前续期，以免中断。",
                "立即续期")
        });

    public static readonly EmailTemplateDefinition Expired = new(PlanExpired, "Plan ended",
        [Name, Workspace, Tier, BillingUrl],
        new Dictionary<string, EmailTemplateText>
        {
            ["en"] = Text("en", "Your {{tier}} plan has ended", "Your account is now on Free.",
                "Your <strong>{{tier}}</strong> plan in <strong>{{workspace_name}}</strong> has ended and your account is now on Free. You can subscribe again at any time.",
                "Subscribe again"),
            ["vi"] = Text("vi", "Gói {{tier}} đã kết thúc", "Tài khoản của bạn đã về gói Free.",
                "Gói <strong>{{tier}}</strong> của bạn tại <strong>{{workspace_name}}</strong> đã kết thúc; tài khoản đã về gói Free. Bạn có thể đăng ký lại bất cứ lúc nào.",
                "Đăng ký lại"),
            ["ja"] = Text("ja", "{{tier}} プランが終了しました", "アカウントは Free になりました。",
                "<strong>{{workspace_name}}</strong> の <strong>{{tier}}</strong> プランが終了し、アカウントは Free になりました。いつでも再登録できます。",
                "再登録する"),
            ["ko"] = Text("ko", "{{tier}} 요금제가 종료되었습니다", "계정이 Free로 변경되었습니다.",
                "<strong>{{workspace_name}}</strong>의 <strong>{{tier}}</strong> 요금제가 종료되어 계정이 Free로 변경되었습니다. 언제든지 다시 구독할 수 있습니다.",
                "다시 구독"),
            ["zh"] = Text("zh", "您的 {{tier}} 套餐已结束", "您的账号已转为 Free。",
                "您在 <strong>{{workspace_name}}</strong> 的 <strong>{{tier}}</strong> 套餐已结束，账号已转为 Free。您可以随时重新订阅。",
                "重新订阅")
        });

    public static readonly IReadOnlyList<EmailTemplateDefinition> All =
        [Activated, Renewed, Upgraded, ChangeScheduled, Canceled, PaymentFailedEmail, Granted, Expiring, Expired];
}
