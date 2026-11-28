using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SSeuropa.Application.Common;
using SSeuropa.Application.DTOs;
using SSeuropa.Application.Services;

namespace SSeuropa.Api.Controllers;

/// <summary>"My profile": the signed-in person manages their own account. Nobody can change someone else's here.</summary>
[ApiController]
[Authorize]
[Route("api/account")]
public class AccountController(AccountService service) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<ApiResponse<UserDto>>> Get(CancellationToken ct)
        => Ok(ApiResponse<UserDto>.Ok(await service.GetAsync(ct)));

    [HttpPut("profile")]
    public async Task<ActionResult<ApiResponse<UserDto>>> UpdateProfile([FromBody] UpdateProfileRequest request, CancellationToken ct)
        => Ok(ApiResponse<UserDto>.Ok(await service.UpdateProfileAsync(request, ct), "Profile saved."));

    /// <summary>Changes the password and signs the account out everywhere (including this browser).</summary>
    [HttpPost("password")]
    public async Task<ActionResult<ApiResponse<object>>> ChangePassword([FromBody] ChangeOwnPasswordRequest request, CancellationToken ct)
    {
        await service.ChangePasswordAsync(request, ct);
        return Ok(ApiResponse<object>.Ok(new { }, "Password changed. Please sign in again with your new password."));
    }

    /// <summary>Step 1 of an email change: checks the password and sends a code to the new address.</summary>
    [HttpPost("email/request")]
    public async Task<ActionResult<ApiResponse<EmailChangeChallengeDto>>> RequestEmailChange([FromBody] RequestEmailChangeRequest request, CancellationToken ct)
        => Ok(ApiResponse<EmailChangeChallengeDto>.Ok(await service.RequestEmailChangeAsync(request, ct), "We sent a code to the new email address."));

    /// <summary>Step 2: the code changes the login email and signs the account out everywhere.</summary>
    [HttpPost("email/confirm")]
    public async Task<ActionResult<ApiResponse<UserDto>>> ConfirmEmailChange([FromBody] ConfirmEmailChangeRequest request, CancellationToken ct)
        => Ok(ApiResponse<UserDto>.Ok(await service.ConfirmEmailChangeAsync(request, ct), "Login email changed. Please sign in again with the new email."));
}
