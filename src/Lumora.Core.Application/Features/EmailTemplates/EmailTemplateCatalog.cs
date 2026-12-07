namespace Lumora.Core.Application.Features.EmailTemplates;

/// <summary>A value an email can show. Required ones block a send when empty; MustAppear ones must be in the content.</summary>
public sealed record EmailTemplateVariable(string Name, bool Required, bool MustAppear, string Sample);

/// <summary>The content an email starts with in one language, before anyone edits it.</summary>
public sealed record EmailTemplateText(string Subject, string Preheader, string Body);

/// <summary>An email Lumora sends, its variables and its built-in content per language.</summary>
public sealed record EmailTemplateDefinition(
    string EventKey,
    string Name,
    IReadOnlyList<EmailTemplateVariable> Variables,
    IReadOnlyDictionary<string, EmailTemplateText> BuiltIn);

/// <summary>The emails Lumora Core sends. Products add theirs here through Core, never by key strings elsewhere.</summary>
public static class EmailTemplateCatalog
{
    public const string FallbackLanguage = "en";
    public static readonly IReadOnlyList<string> Languages = ["en", "vi", "ja", "ko", "zh"];

    public const string UserInvited = "user.invited";
    public const string EmailVerification = "auth.email_verification";
    public const string PasswordReset = "auth.password_reset";
    public const string SupportRequestCreated = "support.request_created";
    public const string SupportRequestReplied = "support.request_replied";
    public const string SupportRequestAssigned = "support.request_assigned";

    public static readonly EmailTemplateDefinition Invitation = new(UserInvited, "Workspace invitation",
    [
        new("workspace_name", true, false, "Bike Rental Co"),
        new("accept_url", true, true, "https://app.example.test/accept-invitation#token=sample"),
        new("expires_at", true, false, "2026-11-24 09:00 UTC"),
        new("recipient_email", false, false, "lan.tran@example.test")
    ],
    new Dictionary<string, EmailTemplateText>
    {
        ["en"] = new("You're invited to {{workspace_name}}", "Accept the invitation to start working together.",
            """
            <h1>You're invited to {{workspace_name}}</h1>
            <p>You have been invited to join <strong>{{workspace_name}}</strong> on Lumora.</p>
            <p><a class="button" href="{{accept_url}}">Accept invitation</a></p>
            <p class="muted">The link works once and expires at {{expires_at}}. New users set a password; existing users sign in with their account. If you were not expecting this invitation, you can ignore this email.</p>
            """),
        ["vi"] = new("Bạn được mời tham gia {{workspace_name}}", "Nhận lời mời để bắt đầu làm việc cùng nhau.",
            """
            <h1>Bạn được mời tham gia {{workspace_name}}</h1>
            <p>Bạn được mời tham gia <strong>{{workspace_name}}</strong> trên Lumora.</p>
            <p><a class="button" href="{{accept_url}}">Nhận lời mời</a></p>
            <p class="muted">Liên kết chỉ dùng được một lần và hết hạn lúc {{expires_at}}. Người dùng mới sẽ đặt mật khẩu; người đã có tài khoản thì đăng nhập. Nếu bạn không chờ lời mời này, hãy bỏ qua email.</p>
            """),
        ["ja"] = new("{{workspace_name}} への招待", "招待を承諾して、一緒に作業を始めましょう。",
            """
            <h1>{{workspace_name}} への招待</h1>
            <p>Lumora の <strong>{{workspace_name}}</strong> に招待されました。</p>
            <p><a class="button" href="{{accept_url}}">招待を承諾</a></p>
            <p class="muted">このリンクは 1 回だけ使用でき、{{expires_at}} に期限切れになります。新しいユーザーはパスワードを設定し、既存のユーザーはアカウントでサインインします。心当たりがない場合は、このメールを無視してください。</p>
            """),
        ["ko"] = new("{{workspace_name}}에 초대되었습니다", "초대를 수락하고 함께 시작하세요.",
            """
            <h1>{{workspace_name}}에 초대되었습니다</h1>
            <p>Lumora의 <strong>{{workspace_name}}</strong>에 초대되었습니다.</p>
            <p><a class="button" href="{{accept_url}}">초대 수락</a></p>
            <p class="muted">이 링크는 한 번만 사용할 수 있으며 {{expires_at}}에 만료됩니다. 새 사용자는 비밀번호를 설정하고, 기존 사용자는 계정으로 로그인합니다. 예상하지 못한 초대라면 이 이메일을 무시하세요.</p>
            """),
        ["zh"] = new("邀请您加入 {{workspace_name}}", "接受邀请，开始一起工作。",
            """
            <h1>邀请您加入 {{workspace_name}}</h1>
            <p>您被邀请加入 Lumora 上的 <strong>{{workspace_name}}</strong>。</p>
            <p><a class="button" href="{{accept_url}}">接受邀请</a></p>
            <p class="muted">此链接只能使用一次，将于 {{expires_at}} 过期。新用户需设置密码，已有用户请使用账号登录。如果您没有预期收到此邀请，请忽略此邮件。</p>
            """)
    });

    public static readonly EmailTemplateDefinition Verification = new(EmailVerification, "Email verification code",
    [
        new("code", true, true, "482913"),
        new("expires_at", true, false, "2026-11-17 09:15 UTC"),
        new("recipient_email", false, false, "lan.tran@example.test")
    ],
    new Dictionary<string, EmailTemplateText>
    {
        ["en"] = new("Your Lumora verification code: {{code}}", "Use this code to confirm your email address.",
            """
            <h1>Confirm your email</h1>
            <p>Your verification code is:</p>
            <p class="code">{{code}}</p>
            <p class="muted">It expires at {{expires_at}}. If you did not ask for it, you can ignore this email.</p>
            """),
        ["vi"] = new("Mã xác thực Lumora của bạn: {{code}}", "Dùng mã này để xác nhận địa chỉ email.",
            """
            <h1>Xác nhận email của bạn</h1>
            <p>Mã xác thực của bạn là:</p>
            <p class="code">{{code}}</p>
            <p class="muted">Mã hết hạn lúc {{expires_at}}. Nếu bạn không yêu cầu mã này, hãy bỏ qua email.</p>
            """),
        ["ja"] = new("Lumora の確認コード: {{code}}", "このコードでメールアドレスを確認してください。",
            """
            <h1>メールアドレスの確認</h1>
            <p>確認コード:</p>
            <p class="code">{{code}}</p>
            <p class="muted">有効期限は {{expires_at}} です。心当たりがない場合は、このメールを無視してください。</p>
            """),
        ["ko"] = new("Lumora 인증 코드: {{code}}", "이 코드로 이메일 주소를 확인하세요.",
            """
            <h1>이메일 확인</h1>
            <p>인증 코드:</p>
            <p class="code">{{code}}</p>
            <p class="muted">{{expires_at}}에 만료됩니다. 요청하지 않았다면 이 이메일을 무시하세요.</p>
            """),
        ["zh"] = new("您的 Lumora 验证码：{{code}}", "使用此验证码确认您的邮箱地址。",
            """
            <h1>确认您的邮箱</h1>
            <p>您的验证码是：</p>
            <p class="code">{{code}}</p>
            <p class="muted">验证码将于 {{expires_at}} 过期。如果不是您本人请求，请忽略此邮件。</p>
            """)
    });

    // The same shape as the verification email (a one-time code), for setting a new password.
    public static readonly EmailTemplateDefinition PasswordResetCode = new(PasswordReset, "Password reset code",
    [
        new("code", true, true, "582014"),
        new("expires_at", true, false, "2026-11-17 09:15 UTC"),
        new("recipient_email", false, false, "lan.tran@example.test")
    ],
    new Dictionary<string, EmailTemplateText>
    {
        ["en"] = new("Your Lumora password reset code: {{code}}", "Use this code to set a new password.",
            """
            <h1>Reset your password</h1>
            <p>Your password reset code is:</p>
            <p class="code">{{code}}</p>
            <p class="muted">It expires at {{expires_at}}. If you did not ask to reset your password, you can ignore this email; your password stays the same.</p>
            """),
        ["vi"] = new("Mã đặt lại mật khẩu Lumora: {{code}}", "Dùng mã này để đặt mật khẩu mới.",
            """
            <h1>Đặt lại mật khẩu</h1>
            <p>Mã đặt lại mật khẩu của bạn là:</p>
            <p class="code">{{code}}</p>
            <p class="muted">Mã hết hạn lúc {{expires_at}}. Nếu bạn không yêu cầu đặt lại mật khẩu, hãy bỏ qua email này; mật khẩu của bạn vẫn giữ nguyên.</p>
            """),
        ["ja"] = new("Lumora のパスワード再設定コード: {{code}}", "このコードで新しいパスワードを設定してください。",
            """
            <h1>パスワードの再設定</h1>
            <p>パスワード再設定コード:</p>
            <p class="code">{{code}}</p>
            <p class="muted">有効期限は {{expires_at}} です。心当たりがない場合は、このメールを無視してください。パスワードは変わりません。</p>
            """),
        ["ko"] = new("Lumora 비밀번호 재설정 코드: {{code}}", "이 코드로 새 비밀번호를 설정하세요.",
            """
            <h1>비밀번호 재설정</h1>
            <p>비밀번호 재설정 코드:</p>
            <p class="code">{{code}}</p>
            <p class="muted">{{expires_at}}에 만료됩니다. 요청하지 않았다면 이 이메일을 무시하세요. 비밀번호는 바뀌지 않습니다.</p>
            """),
        ["zh"] = new("您的 Lumora 密码重置验证码：{{code}}", "使用此验证码设置新密码。",
            """
            <h1>重置密码</h1>
            <p>您的密码重置验证码是：</p>
            <p class="code">{{code}}</p>
            <p class="muted">验证码将于 {{expires_at}} 过期。如果不是您本人请求，请忽略此邮件，您的密码不会改变。</p>
            """)
    });

    // SR-D6: told to the people who handle a support request.
    public static readonly EmailTemplateDefinition SupportCreatedEmail = new(SupportRequestCreated, "New support request",
    [
        new("subject", true, true, "Rented bike will not unlock"),
        new("requester", true, false, "Lan Tran"),
        new("message", false, false, "The app says the lock code is not valid at the riverside station."),
        new("request_url", true, true, "https://app.example.test/admin/help/requests/sample"),
        new("recipient_name", false, false, "Minh Pham")
    ],
    new Dictionary<string, EmailTemplateText>
    {
        ["en"] = new("New support request: {{subject}}", "{{requester}} needs help.",
            """
            <h1>New support request</h1>
            <p><strong>{{requester}}</strong> sent a request: <strong>{{subject}}</strong></p>
            <p class="muted">{{message}}</p>
            <p><a class="button" href="{{request_url}}">Open the request</a></p>
            """),
        ["vi"] = new("Yêu cầu hỗ trợ mới: {{subject}}", "{{requester}} cần hỗ trợ.",
            """
            <h1>Yêu cầu hỗ trợ mới</h1>
            <p><strong>{{requester}}</strong> vừa gửi yêu cầu: <strong>{{subject}}</strong></p>
            <p class="muted">{{message}}</p>
            <p><a class="button" href="{{request_url}}">Mở yêu cầu</a></p>
            """),
        ["ja"] = new("新しいサポートリクエスト: {{subject}}", "{{requester}} さんがサポートを求めています。",
            """
            <h1>新しいサポートリクエスト</h1>
            <p><strong>{{requester}}</strong> さんからのリクエスト: <strong>{{subject}}</strong></p>
            <p class="muted">{{message}}</p>
            <p><a class="button" href="{{request_url}}">リクエストを開く</a></p>
            """),
        ["ko"] = new("새 지원 요청: {{subject}}", "{{requester}}님이 도움을 요청했습니다.",
            """
            <h1>새 지원 요청</h1>
            <p><strong>{{requester}}</strong>님의 요청: <strong>{{subject}}</strong></p>
            <p class="muted">{{message}}</p>
            <p><a class="button" href="{{request_url}}">요청 열기</a></p>
            """),
        ["zh"] = new("新的支持请求：{{subject}}", "{{requester}} 需要帮助。",
            """
            <h1>新的支持请求</h1>
            <p><strong>{{requester}}</strong> 提交了请求：<strong>{{subject}}</strong></p>
            <p class="muted">{{message}}</p>
            <p><a class="button" href="{{request_url}}">打开请求</a></p>
            """)
    });

    // SR-D6: told to the people who handle a support request.
    public static readonly EmailTemplateDefinition SupportRepliedEmail = new(SupportRequestReplied, "Requester replied to a support request",
    [
        new("subject", true, true, "Rented bike will not unlock"),
        new("requester", true, false, "Lan Tran"),
        new("message", false, false, "The app says the lock code is not valid at the riverside station."),
        new("request_url", true, true, "https://app.example.test/admin/help/requests/sample"),
        new("recipient_name", false, false, "Minh Pham")
    ],
    new Dictionary<string, EmailTemplateText>
    {
        ["en"] = new("New reply on: {{subject}}", "{{requester}} wrote again.",
            """
            <h1>{{requester}} replied</h1>
            <p>On the request <strong>{{subject}}</strong>:</p>
            <p class="muted">{{message}}</p>
            <p><a class="button" href="{{request_url}}">Open the request</a></p>
            """),
        ["vi"] = new("Có trả lời mới: {{subject}}", "{{requester}} vừa trả lời.",
            """
            <h1>{{requester}} vừa trả lời</h1>
            <p>Trong yêu cầu <strong>{{subject}}</strong>:</p>
            <p class="muted">{{message}}</p>
            <p><a class="button" href="{{request_url}}">Mở yêu cầu</a></p>
            """),
        ["ja"] = new("新しい返信: {{subject}}", "{{requester}} さんが返信しました。",
            """
            <h1>{{requester}} さんが返信しました</h1>
            <p>リクエスト <strong>{{subject}}</strong>:</p>
            <p class="muted">{{message}}</p>
            <p><a class="button" href="{{request_url}}">リクエストを開く</a></p>
            """),
        ["ko"] = new("새 답장: {{subject}}", "{{requester}}님이 답장했습니다.",
            """
            <h1>{{requester}}님이 답장했습니다</h1>
            <p>요청 <strong>{{subject}}</strong>:</p>
            <p class="muted">{{message}}</p>
            <p><a class="button" href="{{request_url}}">요청 열기</a></p>
            """),
        ["zh"] = new("新的回复：{{subject}}", "{{requester}} 回复了。",
            """
            <h1>{{requester}} 回复了</h1>
            <p>请求 <strong>{{subject}}</strong>：</p>
            <p class="muted">{{message}}</p>
            <p><a class="button" href="{{request_url}}">打开请求</a></p>
            """)
    });

    // SR-D6: told to the people who handle a support request.
    public static readonly EmailTemplateDefinition SupportAssignedEmail = new(SupportRequestAssigned, "Support request assigned",
    [
        new("subject", true, true, "Rented bike will not unlock"),
        new("requester", true, false, "Lan Tran"),
        new("message", false, false, "The app says the lock code is not valid at the riverside station."),
        new("request_url", true, true, "https://app.example.test/admin/help/requests/sample"),
        new("recipient_name", false, false, "Minh Pham"),
        new("assigned_by", true, false, "Hoa Nguyen")
    ],
    new Dictionary<string, EmailTemplateText>
    {
        ["en"] = new("Assigned to you: {{subject}}", "{{assigned_by}} gave you a support request.",
            """
            <h1>A request is yours</h1>
            <p><strong>{{assigned_by}}</strong> assigned you the request <strong>{{subject}}</strong> from {{requester}}.</p>
            <p class="muted">{{message}}</p>
            <p><a class="button" href="{{request_url}}">Open the request</a></p>
            """),
        ["vi"] = new("Bạn được giao: {{subject}}", "{{assigned_by}} vừa giao cho bạn một yêu cầu hỗ trợ.",
            """
            <h1>Bạn được giao một yêu cầu</h1>
            <p><strong>{{assigned_by}}</strong> vừa giao cho bạn yêu cầu <strong>{{subject}}</strong> của {{requester}}.</p>
            <p class="muted">{{message}}</p>
            <p><a class="button" href="{{request_url}}">Mở yêu cầu</a></p>
            """),
        ["ja"] = new("担当になりました: {{subject}}", "{{assigned_by}} さんがサポートリクエストを割り当てました。",
            """
            <h1>リクエストの担当になりました</h1>
            <p><strong>{{assigned_by}}</strong> さんが {{requester}} さんのリクエスト <strong>{{subject}}</strong> をあなたに割り当てました。</p>
            <p class="muted">{{message}}</p>
            <p><a class="button" href="{{request_url}}">リクエストを開く</a></p>
            """),
        ["ko"] = new("담당 배정: {{subject}}", "{{assigned_by}}님이 지원 요청을 배정했습니다.",
            """
            <h1>요청이 배정되었습니다</h1>
            <p><strong>{{assigned_by}}</strong>님이 {{requester}}님의 요청 <strong>{{subject}}</strong>을(를) 배정했습니다.</p>
            <p class="muted">{{message}}</p>
            <p><a class="button" href="{{request_url}}">요청 열기</a></p>
            """),
        ["zh"] = new("已分配给你：{{subject}}", "{{assigned_by}} 给你分配了一个支持请求。",
            """
            <h1>你被分配了一个请求</h1>
            <p><strong>{{assigned_by}}</strong> 把 {{requester}} 的请求 <strong>{{subject}}</strong> 分配给了你。</p>
            <p class="muted">{{message}}</p>
            <p><a class="button" href="{{request_url}}">打开请求</a></p>
            """)
    });

    public static readonly IReadOnlyList<EmailTemplateDefinition> All = [Invitation, Verification, PasswordResetCode, SupportCreatedEmail, SupportRepliedEmail, SupportAssignedEmail,
        .. BillingEmailTemplates.All];

    public static EmailTemplateDefinition? Find(string? eventKey) =>
        All.FirstOrDefault(definition => string.Equals(definition.EventKey, eventKey, StringComparison.Ordinal));

    public static bool IsLanguage(string? language) => language is not null && Languages.Contains(language);

    public static IReadOnlyDictionary<string, string> SampleData(EmailTemplateDefinition definition) =>
        definition.Variables.ToDictionary(variable => variable.Name, variable => variable.Sample, StringComparer.Ordinal);
}
