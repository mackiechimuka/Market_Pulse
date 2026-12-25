
namespace MarketPulse.Api.Modules.Identity;

public interface IAccessTokenService
{
    string CreateAccessToken(User user);
    string CreateAccessToken(User user, IEnumerable<OrganizationMembership> memberships);
}
