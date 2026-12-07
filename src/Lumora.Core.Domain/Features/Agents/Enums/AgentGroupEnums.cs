namespace Lumora.Core.Domain.Enums;

public enum AgentGroupMessageSender { User, Agent, System }

public enum AgentGroupMessageKind { Message, Assignment, Question, Final, Notice, Error, Declined }

public enum AgentGroupRunStatus { Queued, Running, WaitingForUser, Completed, Stopped, Failed }

public enum AgentGroupRunStep { Coordinator, Member }
