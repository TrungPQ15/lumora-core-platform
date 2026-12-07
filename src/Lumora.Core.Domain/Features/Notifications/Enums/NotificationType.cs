namespace Lumora.Core.Domain.Enums;

public enum NotificationType
{
    System = 0,
    Security = 1,
    Agent = 2,
    Learning = 3,
    Welcome = 4,
    Support = 5,
    // An action approval was requested from, or decided for, the user (LumoraOntology actions).
    Approval = 6
}