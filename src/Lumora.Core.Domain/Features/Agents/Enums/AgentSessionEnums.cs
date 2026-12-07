namespace Lumora.Core.Domain.Enums;

// Phase 16 (after Palantir's Agent Stack): where a session waits in its task.
public enum AgentSessionState
{
    // Ready for the next message.
    Idle = 0,
    // The agent asked the person a question (requestClarification); the next message answers it and resumes the run.
    WaitingForInput = 1,
    // The agent returned its typed output; the session takes no more messages.
    Completed = 2
}

// Who started a session.
public enum AgentSessionOrigin
{
    Chat = 0,
    Automation = 1
}

// Chat messages that are not plain conversation (Phase 16).
public enum AgentChatMessageKind
{
    Message = 0,
    // An event that continued the session, for example a proposal decision; shown as a note, sent to the model as data.
    Event = 1,
    // The agent's question to the person (requestClarification).
    Clarification = 2,
    // Connector calls waiting for the person's decision (Phase 19).
    Approval = 3
}

// Phase 17 (Chatbot Studio's thumbs up and down): how the person rated one answer.
public enum AgentMessageFeedback
{
    Helpful = 1,
    NotHelpful = 2
}
