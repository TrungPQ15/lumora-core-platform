namespace Lumora.Core.Domain.Enums;

/// <summary>A messaging app an agent answers customers on (2026-12-07). Stored as text.</summary>
public enum ChannelKind
{
    Telegram = 1,
    Messenger = 2
}

/// <summary>Who answers a customer conversation now.</summary>
public enum ChannelConversationStatus
{
    /// <summary>The agent answers every new message.</summary>
    Agent = 1,
    /// <summary>A person took over (handoff): the agent stays silent until it is given back.</summary>
    Human = 2,
    /// <summary>Done; a new message from the customer opens it again for the agent.</summary>
    Closed = 3
}

public enum ChannelMessageAuthor
{
    Customer = 1,
    Agent = 2,
    Staff = 3,
    /// <summary>A note in the history only (a handoff, a failure); never sent to the customer.</summary>
    System = 4
}

/// <summary>What a message holds; a Note's text is a code the web app words (a handoff reason or a staff action).</summary>
public enum ChannelMessageKind
{
    Text = 1,
    /// <summary>A photo, sticker, file or voice note; its caption, if any, is the text.</summary>
    Attachment = 2,
    Note = 3
}

public enum ChannelDeliveryStatus
{
    Received = 1,
    Sent = 2,
    Failed = 3
}

/// <summary>What became of a channel attachment (2026-12-19). Stored as text.</summary>
public enum ChannelAttachmentStatus
{
    /// <summary>A person's upload, granted and not verified yet.</summary>
    Pending = 1,
    /// <summary>The bytes are kept: the agent and the inbox can read them.</summary>
    Ready = 2,
    /// <summary>A kind Lumora does not keep (video, voice note, animated sticker, unknown file type).</summary>
    Unsupported = 3,
    /// <summary>Larger than the attachment limit (10 MB).</summary>
    TooLarge = 4,
    /// <summary>The app's file could not be downloaded or stored.</summary>
    Failed = 5
}
