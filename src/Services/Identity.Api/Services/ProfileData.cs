using Identity.Api.Data;
using Microsoft.EntityFrameworkCore;
using Shared.Contracts.Profiles;

namespace Identity.Api.Services;

public static class ProfileData
{
    public static async Task<(List<ExperienceDto> Exps, List<EducationDto> Edus)> LoadAsync(
        IdentityDbContext db, Guid userId, CancellationToken ct = default)
    {
        var exps = (await db.UserExperiences.AsNoTracking().Where(x => x.UserId == userId)
                .OrderBy(x => x.SortOrder).ToListAsync(ct))
            .Select(x => new ExperienceDto
            {
                Company = x.Company, Position = x.Position, StartDate = x.StartDate, EndDate = x.EndDate,
                IsCurrent = x.IsCurrent, Description = x.Description
            }).ToList();
        var edus = (await db.UserEducations.AsNoTracking().Where(x => x.UserId == userId)
                .OrderBy(x => x.SortOrder).ToListAsync(ct))
            .Select(x => new EducationDto
            {
                School = x.School, Major = x.Major, Degree = x.Degree, StartYear = x.StartYear, EndYear = x.EndYear
            }).ToList();
        return (exps, edus);
    }
}
