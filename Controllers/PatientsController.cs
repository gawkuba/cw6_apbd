using HospitalApi.Data;
using HospitalApi.Dtos;
using HospitalApi.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace HospitalApi.Controllers;

[ApiController]
[Route("api/patients")]
public class PatientsController : ControllerBase
{
    private readonly HospitalContext _context;

    public PatientsController(HospitalContext context)
    {
        _context = context;
    }

    [HttpGet]
    public async Task<ActionResult<IEnumerable<PatientDto>>> GetPatients([FromQuery] string? search)
    {
        IQueryable<Patient> query = _context.Patients.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(search))
        {
            var pattern = $"%{search.Trim()}%";
            query = query.Where(patient =>
                EF.Functions.Like(patient.FirstName, pattern) ||
                EF.Functions.Like(patient.LastName, pattern));
        }

        var patients = await query
            .OrderBy(patient => patient.LastName)
            .ThenBy(patient => patient.FirstName)
            .Select(patient => new PatientDto
            {
                Pesel = patient.Pesel,
                FirstName = patient.FirstName,
                LastName = patient.LastName,
                Age = patient.Age,
                Sex = patient.Sex ? "Male" : "Female",
                Admissions = patient.Admissions
                    .OrderBy(admission => admission.AdmissionDate)
                    .Select(admission => new AdmissionDto
                    {
                        Id = admission.Id,
                        AdmissionDate = admission.AdmissionDate,
                        DischargeDate = admission.DischargeDate,
                        Ward = new WardDto
                        {
                            Id = admission.Ward.Id,
                            Name = admission.Ward.Name,
                            Description = admission.Ward.Description
                        }
                    })
                    .ToList(),
                BedAssignments = patient.BedAssignments
                    .OrderBy(assignment => assignment.From)
                    .Select(assignment => new BedAssignmentDto
                    {
                        Id = assignment.Id,
                        From = assignment.From,
                        To = assignment.To,
                        Bed = new BedDto
                        {
                            Id = assignment.Bed.Id,
                            BedType = new BedTypeDto
                            {
                                Id = assignment.Bed.BedType.Id,
                                Name = assignment.Bed.BedType.Name,
                                Description = assignment.Bed.BedType.Description
                            },
                            Room = new RoomDto
                            {
                                Id = assignment.Bed.Room.Id,
                                HasTv = assignment.Bed.Room.HasTv,
                                Ward = new WardDto
                                {
                                    Id = assignment.Bed.Room.Ward.Id,
                                    Name = assignment.Bed.Room.Ward.Name,
                                    Description = assignment.Bed.Room.Ward.Description
                                }
                            }
                        }
                    })
                    .ToList()
            })
            .ToListAsync();

        return Ok(patients);
    }

    [HttpPost("{pesel}/bedassignments")]
    public async Task<ActionResult<BedAssignmentDto>> CreateBedAssignment(
        [FromRoute] string pesel,
        [FromBody] CreateBedAssignmentRequest request)
    {
        if (request.To.HasValue && request.To.Value <= request.From)
        {
            return BadRequest("Data zakończenia musi być późniejsza niż data rozpoczęcia.");
        }

        var patientExists = await _context.Patients.AnyAsync(patient => patient.Pesel == pesel);
        if (!patientExists)
        {
            return NotFound($"Nie znaleziono pacjenta o numerze PESEL {pesel}.");
        }

        var bedTypeExists = await _context.BedTypes.AnyAsync(type => type.Name == request.BedType);
        if (!bedTypeExists)
        {
            return NotFound($"Nie znaleziono typu łóżka: {request.BedType}.");
        }

        var wardExists = await _context.Wards.AnyAsync(ward => ward.Name == request.Ward);
        if (!wardExists)
        {
            return NotFound($"Nie znaleziono oddziału: {request.Ward}.");
        }

        var requestedTo = request.To ?? DateTime.MaxValue;

        var freeBed = await _context.Beds
            .Include(bed => bed.BedType)
            .Include(bed => bed.Room)
                .ThenInclude(room => room.Ward)
            .Where(bed => bed.BedType.Name == request.BedType && bed.Room.Ward.Name == request.Ward)
            .Where(bed => !bed.BedAssignments.Any(assignment =>
                assignment.From < requestedTo &&
                (assignment.To ?? DateTime.MaxValue) > request.From))
            .OrderBy(bed => bed.Id)
            .FirstOrDefaultAsync();

        if (freeBed is null)
        {
            return NotFound($"Brak wolnego łóżka typu '{request.BedType}' na oddziale '{request.Ward}' w podanym okresie.");
        }

        var newAssignment = new BedAssignment
        {
            PatientPesel = pesel,
            BedId = freeBed.Id,
            From = request.From,
            To = request.To
        };

        _context.BedAssignments.Add(newAssignment);
        await _context.SaveChangesAsync();

        var response = new BedAssignmentDto
        {
            Id = newAssignment.Id,
            From = newAssignment.From,
            To = newAssignment.To,
            Bed = new BedDto
            {
                Id = freeBed.Id,
                BedType = new BedTypeDto
                {
                    Id = freeBed.BedType.Id,
                    Name = freeBed.BedType.Name,
                    Description = freeBed.BedType.Description
                },
                Room = new RoomDto
                {
                    Id = freeBed.Room.Id,
                    HasTv = freeBed.Room.HasTv,
                    Ward = new WardDto
                    {
                        Id = freeBed.Room.Ward.Id,
                        Name = freeBed.Room.Ward.Name,
                        Description = freeBed.Room.Ward.Description
                    }
                }
            }
        };

        return Created($"/api/patients/{pesel}/bedassignments/{newAssignment.Id}", response);
    }
}
