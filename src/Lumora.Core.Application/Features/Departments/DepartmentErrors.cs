using Lumora.Core.Application.Common;
using Lumora.Core.Application.Errors;

namespace Lumora.Core.Application.Features.Departments;

public static class DepartmentErrors
{
    public static readonly AppError NotFound = new("DEPARTMENT_NOT_FOUND", "The department was not found.", ErrorType.NotFound);
    /// <summary>2026-12-06: a department opens what is shared with it, so only an Owner adds themselves.</summary>
    public static readonly AppError SelfJoin = new("DEPARTMENT_SELF_JOIN",
        "Ask another administrator to add you to a department.", ErrorType.Forbidden);
    public static readonly AppError ParentNotFound = new("DEPARTMENT_PARENT_NOT_FOUND",
        "The parent department was not found.", ErrorType.Validation);
    public static readonly AppError InvalidName = new("DEPARTMENT_INVALID_NAME",
        "Department names need 1 to 120 characters.", ErrorType.Validation);
    public static readonly AppError DescriptionTooLong = new("DEPARTMENT_DESCRIPTION_TOO_LONG",
        "Descriptions can have at most 500 characters.", ErrorType.Validation);
    public static readonly AppError DuplicateName = new("DEPARTMENT_DUPLICATE_NAME",
        "Another department under the same parent already has this name.", ErrorType.Conflict);
    public static readonly AppError Cycle = new("DEPARTMENT_CYCLE",
        "A department cannot move under itself or one of its own sub-departments.", ErrorType.Validation);
    public static readonly AppError HasChildren = new("DEPARTMENT_HAS_CHILDREN",
        "Move or delete the sub-departments first.", ErrorType.Conflict);
    public static readonly AppError InvalidMembers = new("DEPARTMENT_INVALID_MEMBERS",
        "Choose 1 to 100 people who are active members of this workspace.", ErrorType.Validation);
    public static readonly AppError MemberNotFound = new("DEPARTMENT_MEMBER_NOT_FOUND",
        "This person is not in the department.", ErrorType.NotFound);
    public static readonly AppError InAnotherDepartment = new("DEPARTMENT_MEMBER_ELSEWHERE",
        "Some of these people are already in another department. Transfer them instead.", ErrorType.Conflict);
    public static readonly AppError SameDepartment = new("DEPARTMENT_SAME_DEPARTMENT",
        "Choose a different department to transfer to.", ErrorType.Validation);
    public static readonly AppError TooManyUsers = new("DEPARTMENT_TOO_MANY_USERS",
        "Ask for at most 200 people at a time.", ErrorType.Validation);
    public static readonly AppError InvalidQuery = new("DEPARTMENT_INVALID_QUERY",
        "Searches can have at most 100 characters.", ErrorType.Validation);
}
