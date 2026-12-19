using Microsoft.EntityFrameworkCore;
using UNAFinal.Core.Common;
using UNAFinal.Core.Domain;
using UNAFinal.Core.Services;

namespace UNAFinal.Core.Data;

public static class DatabaseSeeder
{
    public const string AdminEmail = "admin@una.dswd.gov.ph";
    public const string AdminPassword = "Admin@2025";
    public const string RosaEmail = "r.santos@una.dswd.gov.ph";
    public const string FocalPassword = "Focal@2025";

    public static Task InitializeAsync(IDbContextFactory<UnaDbContext> factory) =>
        InitializeWithReportAsync(factory);

    public static async Task<DatabaseIntegrityReport> InitializeWithReportAsync(IDbContextFactory<UnaDbContext> factory)
    {
        var db = await factory.CreateDbContextAsync().ConfigureAwait(false);
        await using var _ = db.ConfigureAwait(false);
        DatabaseIntegrityReport report;
        if (db.Database.IsSqlServer())
        {
            await db.Database.MigrateAsync().ConfigureAwait(false);
            report = new DatabaseIntegrityReport
            {
                UniquePcnConstraintApplied = true,
                ForeignKeyCheckPassed = true,
                IntegrityCheckPassed = true,
                IntegrityMessage = "SQL Server schema verified via EF Core Migrations."
            };
        }
        else
        {
            await db.Database.EnsureCreatedAsync().ConfigureAwait(false);
            report = await DatabaseIntegrityMigrator.EnsureSchemaAndIntegrityAsync(db).ConfigureAwait(false);
        }

        if (await db.Users.AnyAsync().ConfigureAwait(false)) return report;
        await new Builder(db).BuildAsync().ConfigureAwait(false);
        return report;
    }

    private sealed class Builder
    {
        private readonly UnaDbContext _db;
        private readonly Random _rnd = new(2025);
        private readonly HashSet<string> _names = new();
        private readonly List<Client> _clients = new();
        private User _admin = null!;
        private int _nameCounter;

        private static readonly DateTime Anchor = new(2025, 9, 30);

        public Builder(UnaDbContext db) => _db = db;

        private static readonly string[] FemaleFirst = { "Soledad", "Marites", "Lourdes", "Remedios", "Josefina", "Corazon", "Teresita", "Rowena", "Analyn", "Cristina", "Gemma", "Liza", "Imelda", "Norma", "Evelyn", "Jocelyn", "Mercedes", "Felicidad", "Rosalinda", "Maribel", "Divina", "Luzviminda", "Cecilia", "Elena", "Perla" };
        private static readonly string[] MaleFirst = { "Roberto", "Eduardo", "Ramon", "Narciso", "Domingo", "Ernesto", "Alfredo", "Rodolfo", "Benigno", "Cesar", "Danilo", "Efren", "Florante", "Gregorio", "Herminio", "Isidro", "Jaime", "Leonardo", "Mariano", "Nestor", "Orlando", "Pedro", "Renato", "Salvador", "Teodoro" };
        private static readonly string[] LastNames = { "Martinez", "Dela Cruz", "Garcia", "Reyes", "Ramos", "Mendoza", "Torres", "Flores", "Aquino", "Villanueva", "Castillo", "Bautista", "Gonzales", "Navarro", "Santiago", "Domingo", "Pascual", "Mercado", "Soriano", "Valdez", "Salazar", "Abad", "Tolentino", "Panganiban", "Manalo", "Enriquez", "Cabrera", "Estrada", "Concepcion", "Lacson", "Macaraeg", "Ocampo", "Zamora", "Villareal", "Alcantara" };
        private static readonly (string Barangay, string City, string Province)[] RegionXiLocations =
        {
            ("Matina Crossing", "Davao City", "Davao del Sur"),
            ("Buhangin", "Davao City", "Davao del Sur"),
            ("Talomo", "Davao City", "Davao del Sur"),
            ("Toril", "Davao City", "Davao del Sur"),
            ("Agdao", "Davao City", "Davao del Sur"),
            ("San Pedro", "Davao City", "Davao del Sur"),
            ("Visayan Village", "Tagum City", "Davao del Norte"),
            ("San Francisco", "Panabo City", "Davao del Norte"),
            ("Zone III", "Digos City", "Davao del Sur"),
            ("Dahican", "Mati City", "Davao Oriental")
        };
        private static readonly string[] StreetNames =
        {
            "Rizal St.", "Mabini St.", "Bonifacio St.", "Quirino Ave.", "Roxas Ave.",
            "Lapu-Lapu St.", "San Pedro St.", "Luna St.", "Burgos St.", "Magsaysay Ave."
        };
        private static readonly string[] Offices =
        {
            "Municipal Social Welfare and Development Office", "SPMC Malasakit Center", "Provincial Health Office",
            "City Social Welfare and Development Office (CSWDO)", "DSWD Field Office XI Crisis Intervention Unit",
            "PhilHealth Regional Office XI", "DepEd Davao Region Division Office", "TESDA Region XI Office"
        };
        private static readonly string[] Occupations = { "Vendor", "Tricycle driver", "Farmer", "Laundrywoman", "Construction worker", "Barangay health worker", "Fisherfolk", "Unemployed", "Janitor", "Sari-sari store owner" };

        private static readonly Dictionary<string, string[]> ConcernsBySector = new()
        {
            [Lists.Sectors[0]] = new[] { "Medical assistance", "Burial / funeral assistance", "Food assistance", "Educational assistance", "Livelihood loss", "Transportation assistance" },
            [Lists.Sectors[1]] = new[] { "Psychosocial support", "Food assistance", "Livelihood loss", "Transportation assistance" },
            [Lists.Sectors[2]] = new[] { "Medical assistance", "Transportation assistance", "Food assistance", "Livelihood loss" },
            [Lists.Sectors[3]] = new[] { "Educational assistance", "Food assistance", "Medical assistance", "Psychosocial support" },
            [Lists.Sectors[4]] = new[] { "Medical assistance", "Burial / funeral assistance", "Disaster-related assistance", "Food assistance" },
            [Lists.Sectors[5]] = new[] { "Psychosocial support", "Transportation assistance", "Food assistance" },
            [Lists.Sectors[6]] = new[] { "Medical assistance", "Psychosocial support", "Transportation assistance" },
        };

        public async Task BuildAsync()
        {
            var dbRoles = await _db.Roles.AsNoTracking().Select(r => r.RoleId).ToListAsync();
            foreach (var (roleId, roleName, desc) in RoleCatalog.SeedRoles)
            {
                if (!dbRoles.Contains(roleId, StringComparer.Ordinal))
                {
                    _db.Roles.Add(new Role
                    {
                        RoleId = roleId,
                        RoleName = roleName,
                        Description = desc,
                        CreatedAt = Anchor.AddYears(-1)
                    });
                }
            }

            var admin = new User
            {
                Username = "admin",
                FirstName = "System",
                LastName = "Administrator",
                Name = "Administrator",
                Email = AdminEmail,
                ContactNumber = "09170000000",
                RoleId = RoleIds.Administrator,
                Position = "System Administrator",
                SessionVersion = 1,
                CreatedAt = Anchor.AddYears(-1)
            };
            admin.PasswordHash = PasswordHasher.Hash(AdminPassword);
            _admin = admin;

            var focalDefs = new[]
            {
                ("Rosa Mae", "Santos", "r.santos", RosaEmail, "09171000001", "Social Welfare Officer II", Lists.Sectors[0]),
                ("Maria Lourdes", "Villanueva", "m.villanueva", "m.villanueva@una.dswd.gov.ph", "09171000002", "Social Welfare Officer I", Lists.Sectors[1]),
                ("Jose Ramon", "Aquino", "j.aquino", "j.aquino@una.dswd.gov.ph", "09171000003", "Social Welfare Officer II", Lists.Sectors[2]),
                ("Angelica", "Dela Cruz", "a.delacruz", "a.delacruz@una.dswd.gov.ph", "09171000004", "Community Development Officer", Lists.Sectors[3]),
                ("Ricardo", "Bautista", "r.bautista", "r.bautista@una.dswd.gov.ph", "09171000005", "Social Welfare Officer I", Lists.Sectors[4]),
            };
            var focals = focalDefs.Select(d => new User
            {
                FirstName = d.Item1,
                LastName = d.Item2,
                Name = $"{d.Item1} {d.Item2}",
                Username = d.Item3,
                Email = d.Item4,
                ContactNumber = d.Item5,
                Position = d.Item6,
                Sector = d.Item7,
                RoleId = RoleIds.FocalPerson,
                PasswordHash = PasswordHasher.Hash(FocalPassword),
                SessionVersion = 1,
                CreatedAt = Anchor.AddYears(-1)
            }).ToList();

            _db.Users.Add(admin);
            _db.Users.AddRange(focals);
            await _db.SaveChangesAsync();
            admin.StaffId = Domain.User.FormatStaffId(admin.Id);
            foreach (var f in focals)
                f.StaffId = Domain.User.FormatStaffId(f.Id);
            await _db.SaveChangesAsync();
            foreach (var f in focals)
                _db.SectorAssignments.Add(new SectorAssignment
                {
                    UserId = f.Id, Sector = f.Sector!, AssignedById = admin.Id, AssignedByName = admin.Name,
                    AssignedAt = Anchor.AddMonths(-10), IsCurrent = true
                });

            var rosa = focals[0];
            var statusPlan = Plan((CaseStatus.PendingDocuments, 6), (CaseStatus.ReadyForIntake, 5), (CaseStatus.Referred, 6),
                (CaseStatus.InProgress, 8), (CaseStatus.Confirmed, 8), (CaseStatus.Closed, 12));
            BuildClients(rosa, rosa.Sector!, statusPlan, new[] { 0, 1, 2, 3, 4, 5, 6, 7, 8 }, firstNameOverride: "Soledad Martinez");

            BuildClients(focals[1], rosa.Sector!, Plan((CaseStatus.PendingDocuments, 1), (CaseStatus.Referred, 1), (CaseStatus.InProgress, 1)), Array.Empty<int>());
            BuildClients(rosa, Lists.Sectors[4], Plan((CaseStatus.PendingDocuments, 1), (CaseStatus.InProgress, 1)), Array.Empty<int>());

            for (var i = 1; i < focals.Count; i++)
            {
                var statuses = Plan((CaseStatus.PendingDocuments, 2), (CaseStatus.ReadyForIntake, 1), (CaseStatus.Referred, 1),
                    (CaseStatus.InProgress, 2), (CaseStatus.Confirmed, 2), (CaseStatus.Closed, 4));
                BuildClients(focals[i], focals[i].Sector!, statuses, new[] { 6, 7, 8 });
            }

            _db.Clients.AddRange(_clients);
            await _db.SaveChangesAsync();

            foreach (var c in _clients)
            {
                if (c.Intakes.Count == 1)
                {
                    var intakeId = c.Intakes[0].Id;
                    foreach (var r in c.Referrals)
                        r.IntakeFormId = intakeId;
                }
            }
            if (_clients.Any(c => c.Referrals.Count > 0))
                await _db.SaveChangesAsync();

            await SeedReturningMultiVisitCasesAsync(focals[0]);

            SeedReports(focals);
            await _db.SaveChangesAsync();
            SeedAudit(focals);
            await _db.SaveChangesAsync();
        }

        private static List<CaseStatus> Plan(params (CaseStatus, int)[] parts) =>
            parts.SelectMany(p => Enumerable.Repeat(p.Item1, p.Item2)).ToList();

        private void BuildClients(User focal, string sector, List<CaseStatus> statuses, int[] eligibleMonthsZeroBased, string? firstNameOverride = null)
        {
            var concerns = ConcernsBySector[sector];
            var eligibleIndex = 0;
            for (var i = 0; i < statuses.Count; i++)
            {
                var status = statuses[i];
                var female = sector == Lists.Sectors[1] || _rnd.Next(100) < 55;
                var (first, last) = firstNameOverride is not null && i == 0 && _clients.Count == 0
                    ? (firstNameOverride.Split(' ')[0], firstNameOverride.Split(' ')[1])
                    : NextName(female);
                var focalSeq = (int)PrefixedIdRules.ExtractTrailingDigitsOrDefault(focal.Id, 1);
                var concern = concerns[(i + (focalSeq % 3)) % concerns.Length];

                var registered = Anchor.AddDays(-_rnd.Next(25, 140));
                DateTime? confirmed = null, closed = null;
                if (status is CaseStatus.Confirmed or CaseStatus.Closed)
                {
                    var month = eligibleMonthsZeroBased[eligibleIndex % eligibleMonthsZeroBased.Length];
                    var activity = new DateTime(2025, month + 1, 5 + (eligibleIndex * 3) % 20);
                    eligibleIndex++;
                    if (status == CaseStatus.Closed) { closed = activity; confirmed = activity.AddDays(-_rnd.Next(4, 12)); }
                    else confirmed = activity;
                    registered = confirmed.Value.AddDays(-_rnd.Next(35, 75));
                }
                else
                {
                    var offset = status switch
                    {
                        CaseStatus.PendingDocuments => _rnd.Next(2, 45),
                        CaseStatus.ReadyForIntake => _rnd.Next(15, 60),
                        CaseStatus.Referred => _rnd.Next(30, 80),
                        _ => _rnd.Next(45, 110)
                    };
                    registered = Anchor.AddDays(-offset);
                }

                var age = sector switch
                {
                    var s when s == Lists.Sectors[3] => _rnd.Next(5, 18),
                    var s when s == Lists.Sectors[1] => _rnd.Next(20, 56),
                    var s when s == Lists.Sectors[2] => _rnd.Next(8, 66),
                    _ => _rnd.Next(24, 72)
                };
                var isMinor = age < 18;
                var birthdateUnknown = !isMinor && i % 13 == 2;
                var adultRep = !isMinor && !birthdateUnknown && i % 17 == 1;
                var rep = isMinor
                    ? NextRepresentative(last, "Parent")
                    : adultRep ? NextRepresentative(last, age >= 60 ? "Child" : "Spouse") : null;
                var loc = RegionXiLocations[_rnd.Next(RegionXiLocations.Length)];
                var street = $"{_rnd.Next(1, 300)} {StreetNames[_rnd.Next(StreetNames.Length)]}";
                DateTime? clientDob = birthdateUnknown ? null : registered.Date.AddYears(-age).AddDays(-_rnd.Next(1, 300));
                string clientPcn;
                do
                {
                    clientPcn = $"00{_rnd.Next(10, 99)}-{_rnd.Next(1000, 9999)}-{_rnd.Next(1000, 9999)}";
                } while (!_clients.All(ex => !string.Equals(ex.Pcn, clientPcn, StringComparison.OrdinalIgnoreCase)));
                var fullAddr = AddressHelper.Compose(street, loc.Barangay, loc.City, loc.Province, "Region XI");

                var client = new Client
                {
                    Pcn = clientPcn,
                    FirstName = first, LastName = last, FullName = $"{first} {last}",
                    DateOfBirth = clientDob, BirthdateUnknown = birthdateUnknown,
                    Age = age, Sex = female ? "Female" : "Male",
                    CivilStatus = isMinor ? "Single" : Lists.CivilStatuses[_rnd.Next(Lists.CivilStatuses.Length)],
                    Address = fullAddr,
                    HouseNumberStreet = street,
                    Barangay = loc.Barangay,
                    CityMunicipality = loc.City,
                    ProvinceDistrict = loc.Province,
                    Region = "Region XI",
                    ContactNumber = $"09{_rnd.Next(17, 99)}{_rnd.Next(1000000, 9999999)}",
                    Sector = sector, Concern = concern, RegisteredDate = registered.Date,
                    AssignedFocalPersonId = focal.Id, Status = status,
                    ConfirmedDate = confirmed?.Date, ClosedDate = closed?.Date,
                    RepresentativeName = rep is null ? "" : $"{rep.FirstName} {rep.LastName}",
                    CreatedAt = registered.Date.AddHours(1)
                };
                client.ServiceHours = status switch
                {
                    CaseStatus.PendingDocuments => 0,
                    CaseStatus.ReadyForIntake => 0.5 * _rnd.Next(1, 3),
                    CaseStatus.Referred => 0.5 * _rnd.Next(2, 7),
                    CaseStatus.InProgress => 0.5 * _rnd.Next(4, 13),
                    CaseStatus.Confirmed => 0.5 * _rnd.Next(8, 19),
                    _ => 0.5 * _rnd.Next(10, 25)
                };

                AddDocuments(client, focal, i);
                AddIntake(client, rep, focal, street, loc);
                AddHistoryAndWork(client, focal);
                if (status is CaseStatus.Confirmed or CaseStatus.Closed)
                    client.AccomplishmentRemarks = Remarks(client);
                _clients.Add(client);
            }
        }

        private static int Key(Client c) => c.FirstName.Length * 7 + c.LastName.Length * 3 + c.Age;

        private (string, string) NextName(bool female)
        {
            var firsts = female ? FemaleFirst : MaleFirst;
            for (var attempt = 0; attempt < firsts.Length * LastNames.Length; attempt++)
            {
                var idx = _nameCounter++;
                var first = firsts[idx % firsts.Length];
                var last = LastNames[(idx / firsts.Length * 7 + idx) % LastNames.Length];
                if (_names.Add($"{first} {last}")) return (first, last);
            }
            var fallback = _nameCounter++;
            return (firsts[fallback % firsts.Length], LastNames[fallback % LastNames.Length]);
        }

        private RepresentativeInfo NextRepresentative(string lastName, string relationship = "Parent")
        {
            var (f, _) = NextName(true);
            return new RepresentativeInfo { FirstName = f, LastName = lastName, Relationship = relationship, ContactNumber = $"09{_rnd.Next(17, 99)}{_rnd.Next(1000000, 9999999)}" };
        }

        private void AddDocuments(Client c, User focal, int index)
        {
            var doneCount = c.Status == CaseStatus.PendingDocuments ? index % 4 : Lists.RequiredDocuments.Length;
            for (var i = 0; i < Lists.RequiredDocuments.Length; i++)
            {
                var done = i < doneCount;
                c.Documents.Add(new DocumentItem
                {
                    Name = Lists.RequiredDocuments[i], IsComplete = done,
                    UpdatedAt = done ? c.RegisteredDate.AddDays(i % 3).AddHours(9) : null,
                    UpdatedByName = done ? focal.Name : null
                });
            }
        }

        private void AddIntake(Client c, RepresentativeInfo? rep, User focal, string street, (string Barangay, string City, string Province) loc)
        {
            var visitDate = c.RegisteredDate.AddDays(3) > Anchor ? Anchor : c.RegisteredDate.AddDays(3);
            var intake = new IntakeForm
            {
                UpdatedAt = visitDate,
                EncodedByUserId = focal.Id,
                EncodedByName = focal.Name,
                IntakeCode = $"INT-{c.RegisteredDate:yyyyMMdd}-{_clients.Count + 1:0000}",
                SixMonthIncomes = IntakeCalculations.DefaultSixMonthIncomes()
            };
            intake.Visit.Office = "Field Office XI";
            intake.Visit.VisitDate = visitDate;
            intake.Visit.VisitTime = "09:30";
            intake.Visit.Pcn = c.Pcn;

            if (rep is not null)
            {
                var repAge = c.Age + _rnd.Next(22, 35);
                intake.Information = new InformationSheet
                {
                    Pcn = c.Pcn,
                    FirstName = rep.FirstName,
                    LastName = rep.LastName,
                    MobileNumber = rep.ContactNumber,
                    HouseNumberStreet = street,
                    Barangay = loc.Barangay,
                    CityMunicipality = loc.City,
                    ProvinceDistrict = loc.Province,
                    Region = "Region XI",
                    CompleteAddress = c.Address
                };
                intake.Beneficiary = new BeneficiaryInfo
                {
                    SameAsClient = false,
                    FirstName = c.FirstName,
                    LastName = c.LastName,
                    DateOfBirth = c.DateOfBirth,
                    BirthdateUnknown = c.BirthdateUnknown,
                    ReportedAge = c.BirthdateUnknown ? c.Age : null,
                    Sex = c.Sex,
                    Age = c.DateOfBirth is not null ? IntakeCalculations.CompletedYears(c.DateOfBirth, visitDate) ?? c.Age : c.Age,
                    CivilStatus = c.CivilStatus,
                    MobileNumber = c.ContactNumber,
                    HouseNumberStreet = street,
                    Barangay = loc.Barangay,
                    CityMunicipality = loc.City,
                    ProvinceDistrict = loc.Province,
                    Region = "Region XI",
                    CompleteAddress = c.Address,
                    RelationshipToRepresentative = rep.Relationship
                };
                intake.Information.DateOfBirth = visitDate.AddYears(-repAge).AddDays(-_rnd.Next(1, 300));
                intake.Information.Age = IntakeCalculations.CompletedYears(intake.Information.DateOfBirth, visitDate);
            }
            else
            {
                intake.Information = new InformationSheet
                {
                    Pcn = c.Pcn,
                    FirstName = c.FirstName,
                    LastName = c.LastName,
                    DateOfBirth = c.DateOfBirth,
                    BirthdateUnknown = c.BirthdateUnknown,
                    ReportedAge = c.BirthdateUnknown ? c.Age : null,
                    Sex = c.Sex,
                    Age = c.DateOfBirth is not null ? IntakeCalculations.CompletedYears(c.DateOfBirth, visitDate) ?? c.Age : c.Age,
                    CivilStatus = c.CivilStatus,
                    MobileNumber = c.ContactNumber,
                    HouseNumberStreet = street,
                    Barangay = loc.Barangay,
                    CityMunicipality = loc.City,
                    ProvinceDistrict = loc.Province,
                    Region = "Region XI",
                    CompleteAddress = c.Address
                };
                intake.Beneficiary = new BeneficiaryInfo
                {
                    SameAsClient = true,
                    FirstName = c.FirstName,
                    LastName = c.LastName,
                    DateOfBirth = c.DateOfBirth,
                    BirthdateUnknown = c.BirthdateUnknown,
                    ReportedAge = c.BirthdateUnknown ? c.Age : null,
                    Sex = c.Sex,
                    Age = intake.Information.Age,
                    CivilStatus = c.CivilStatus,
                    MobileNumber = c.ContactNumber,
                    HouseNumberStreet = street,
                    Barangay = loc.Barangay,
                    CityMunicipality = loc.City,
                    ProvinceDistrict = loc.Province,
                    Region = "Region XI",
                    CompleteAddress = c.Address,
                    RelationshipToRepresentative = "Self"
                };
            }
            intake.Assessment.ProblemPresented = c.Concern;
            intake.SectorClass.Categories.Add(c.Sector);
            if (IntakeLists.DefaultTargetSectorFor(c.Sector) is { } code)
            {
                intake.SectorClass.TargetSectors.Add(code);
                if (code == "PWD") intake.SectorClass.ShowDisabilityTypes = true;
            }
            if (c.Age >= 60 && !intake.SectorClass.TargetSectors.Contains("SC"))
                intake.SectorClass.TargetSectors.Add("SC");
            if (intake.SectorClass.TargetSectors.Count == 0)
                intake.SectorClass.TargetSectors.Add(c.Age is >= 15 and <= 30 ? "YNSP" : "FHONA");
            intake.Consent.PrintedName = IntakeService.ConfirmedSignerPrintedName(intake.Information);

            var full = c.Status >= CaseStatus.Referred;
            var partial = c.Status == CaseStatus.ReadyForIntake && Key(c) % 2 == 0;
            if (full || partial)
            {
                var info = intake.Information;
                var incomeProfile = Key(c) % 7; // 0 = zero income, 1..3 = regular employed, 4..6 = irregular/self-employed
                var isZeroIncome = incomeProfile == 0;
                var isRegular = incomeProfile is 1 or 2 or 3;

                info.Occupation = isZeroIncome ? "Unemployed" : Occupations[_rnd.Next(Occupations.Length)];
                if (info.Occupation == "Unemployed" && !isZeroIncome) info.Occupation = "Vendor";
                info.MonthlyIncome = isZeroIncome ? 0m : _rnd.Next(4, 16) * 1000m;

                // Single-visit UNA clients always record ClientType = "New"; external pre-UNA aid stays distinct from UNA visit count
                info.HasPreviousDswdAssistance = _rnd.Next(4) == 0;
                info.PreviousDswdAssistance = info.HasPreviousDswdAssistance == true;
                if (info.PreviousDswdAssistance)
                {
                    intake.PreviousAidEntries.Add(new PreviousAidEntry
                    {
                        SortOrder = 0,
                        Description = "AICS Food / Medical Relief (External Pre-UNA Record)",
                        DateReceived = c.RegisteredDate.AddMonths(-6)
                    });
                    info.PreviousAssistanceCount = 1;
                }
                if (rep is not null)
                {
                    intake.Information.Sex = "Female";
                    intake.Information.CivilStatus = "Married";
                }
                var isMed = c.Concern == "Medical assistance";
                var isFun = c.Concern.StartsWith("Burial");
                intake.Purpose = new PurposeAssistance
                {
                    Aics = true,
                    AicsPurpose = c.Concern,
                    PurposeOfAssistance = c.Concern,
                    ClientType = "New",
                    ClientSource = "Walk-in",
                    Mode = _rnd.Next(5) == 0 ? "Malasakit Center" : "Onsite",
                    IsMedicalCase = isMed,
                    IsFuneralCase = isFun,
                    Diagnosis = isMed ? DiagnosisFor(c.Concern) : "",
                    CauseOfDeath = isFun ? "Acute cardiorespiratory failure (death certificate verified)" : "",
                    AmountNeeded = _rnd.Next(2, 12) * 1000m,
                    OutrightCash = true,
                    GuaranteeLetter = isMed
                };
                intake.Visit.ClientType = "New";
                intake.Visit.ModeOfVisit = intake.Purpose.ClientSource;
                intake.Visit.ServiceLocation = intake.Purpose.Mode;

                var householdExtra = isZeroIncome ? 0m : _rnd.Next(0, 4) * 1000m;
                intake.Income = isZeroIncome
                    ? new IncomeResources { EmployedCount = 0, SeasonalWorkerCount = 0, Employed = false, SeasonalEmployee = false, SelfEmployed = false, CombinedFamilyIncome = 0m }
                    : isRegular
                        ? new IncomeResources { EmployedCount = 1, SeasonalWorkerCount = 0, Employed = true, EmployedIncome = info.MonthlyIncome, CombinedFamilyIncome = info.MonthlyIncome + householdExtra }
                        : new IncomeResources { EmployedCount = 0, SeasonalWorkerCount = 1, Employed = false, SeasonalEmployee = true, SelfEmployed = true, SelfEmployedIncome = info.MonthlyIncome, CombinedFamilyIncome = info.MonthlyIncome + householdExtra };

                intake.Budget = new BudgetExpenses
                {
                    MonthlyExpenses = isZeroIncome ? 1800m : info.MonthlyIncome + 2000m,
                    HasEmergencyFund = false,
                    EmergencyFund = false,
                    SavingsAmount = 0m
                };
                intake.Crisis = new CrisisSeverity
                {
                    DiseaseDuration = "Recently diagnosed (3 months or less)",
                    Duration = $"{_rnd.Next(1, 8)} weeks",
                    HadRecentCrisis = true,
                    PreviousCrisis = true,
                    Hospitalization = isMed,
                    LossOfLivelihood = c.Concern == "Livelihood loss",
                    Death = isFun
                };
                intake.Support = new SupportSystems { Family = true, Relatives = _rnd.Next(2) == 0, ChurchFaith = _rnd.Next(3) == 0 };
                intake.External = new ExternalResources { PhilHealth = isMed, SeniorCitizenBenefits = c.Age >= 60, PwdBenefits = c.Sector == Lists.Sectors[2], NotApplicable = false };
                intake.SelfHelp = new SelfHelp { SoughtWorkOrExtraIncome = true, EmploymentRelated = true, EmploymentDetails = "Seeking odd jobs while awaiting assistance." };
                var hasVuln = c.Age >= 60 || c.Age < 18 || c.Sector == Lists.Sectors[2];
                intake.Risks = new RiskFactors
                {
                    HasVulnerableMember = hasVuln,
                    ElderlyHouseholdMembers = c.Age >= 60,
                    ChildInNeed = c.Age < 18,
                    PersonWithDisability = c.Sector == Lists.Sectors[2],
                    HardToSecureEmployment = isZeroIncome || c.Concern == "Livelihood loss",
                    Unemployment = isZeroIncome || c.Concern == "Livelihood loss"
                };

                if (isZeroIncome)
                {
                    intake.SectorClass.Subcategories.Add("No Regular Income");
                    intake.SectorClass.BelowMinimumMonthlyIncome = null;
                }
                else
                {
                    intake.SectorClass.Subcategories.Add("Below Minimum Wage Earner");
                    intake.SectorClass.BelowMinimumMonthlyIncome = info.MonthlyIncome;
                }
                if (c.Sector == Lists.Sectors[2])
                {
                    intake.SectorClass.ShowDisabilityTypes = true;
                    intake.SectorClass.DisabilityTypes.Add("Physical Disability");
                }

                // Populate 6-month income sources consistently with regular/irregular vs genuine zero-income profile
                if (!isZeroIncome)
                {
                    var monthly = info.MonthlyIncome!.Value;
                    if (isRegular)
                    {
                        intake.SixMonthIncomes[0].IsSelected = true;
                        intake.SixMonthIncomes[0].Amount = monthly * 6m;
                        intake.IncomeSources.Add(new IncomeSource { SortOrder = 0, Source = "Regular wages / salary", Amount = monthly });
                    }
                    else
                    {
                        var irregSixMonth = monthly * 4.5m;
                        intake.SixMonthIncomes[1].IsSelected = true;
                        intake.SixMonthIncomes[1].Amount = irregSixMonth;
                        if (_clients.Count % 4 == 0)
                        {
                            intake.SixMonthIncomes[4].IsSelected = true;
                            intake.SixMonthIncomes[4].Amount = 4500m;
                        }
                        intake.IncomeSources.Add(new IncomeSource { SortOrder = 0, Source = "Seasonal / informal livelihood", Amount = monthly });
                    }
                }

                intake.Assessment.SocialWorkerAssessment = $"Household is eligible for {c.Concern.ToLowerInvariant()}; documents verified during interview.";
                intake.Plan = new AssistancePlan
                {
                    CashRelief = true,
                    MedicalAssistance = isMed,
                    FuneralAssistance = isFun,
                    FoodPacks = c.Concern == "Food assistance",
                    TransportationAssistance = c.Concern.StartsWith("Transportation"),
                    EducationalAssistance = c.Concern.StartsWith("Educational"),
                    Counseling = c.Concern.StartsWith("Psychosocial"),
                    OnwardReferral = c.Status >= CaseStatus.Referred,
                    ReferredToOffice = c.Status >= CaseStatus.Referred ? Offices[Key(c) % Offices.Length] : "",
                    ReferralNotes = c.Status >= CaseStatus.Referred ? $"Endorsed for {c.Concern.ToLowerInvariant()} support." : "",
                    AssistancePurposes = c.Concern,
                    FundSource = "CBSS GRANTS",
                    CbssGrantAmount = _rnd.Next(2, 9) * 1000m,
                    Interviewer = focal.Name
                };
                intake.FamilyMembers.Add(new FamilyMember
                {
                    SortOrder = 0,
                    Name = rep is not null ? $"{rep.FirstName} {rep.LastName}" : $"{c.FirstName} {c.LastName}",
                    Relationship = rep is not null ? rep.Relationship : "Self",
                    Age = intake.Information.Age,
                    Occupation = info.Occupation,
                    Income = info.MonthlyIncome
                });
                intake.FamilyMembers.Add(new FamilyMember
                {
                    SortOrder = 1,
                    Name = $"Minor {c.LastName}",
                    Relationship = "Child",
                    Age = _rnd.Next(3, 15),
                    Occupation = "Student",
                    Income = 0m
                });
                if (full)
                {
                    var completedAt = visitDate.AddDays(1) > Anchor ? Anchor : visitDate.AddDays(1);
                    var isReviewed = c.Status is CaseStatus.Confirmed or CaseStatus.Closed && Key(c) % 2 == 0;
                    intake.IsCompleted = true;
                    intake.CompletedAt = completedAt;
                    intake.SubmittedAt = completedAt;
                    intake.Status = isReviewed ? IntakeWorkflowStatus.Reviewed : IntakeWorkflowStatus.SubmittedForReview;
                    intake.Consent.PrintedName = IntakeService.ConfirmedSignerPrintedName(intake.Information);
                    intake.Consent.ConsentAcknowledged = true;
                    intake.Consent.VerificationMethod = "Signature";
                    intake.Consent.SignedFormReference = $"FOXI-CONSENT-{c.RegisteredDate:yyyy}-{_clients.Count + 1:0000}";
                    intake.Consent.InterviewerName = focal.Name;
                    intake.Consent.InterviewerSignatureConfirmed = true;
                    if (isReviewed)
                    {
                        intake.ReviewedById = _admin.Id;
                        intake.ReviewedByName = _admin.Name;
                        intake.ReviewedAt = completedAt.AddHours(6);
                        intake.Consent.ReviewerName = _admin.Name;
                        intake.Consent.ReviewerSignatureConfirmed = true;
                        intake.Consent.ReviewerSignedFormReference = $"FOXI-REV-{completedAt:yyyy}-{_clients.Count + 1:0000}";
                    }
                }
            }
            IntakeService.ApplyCalculatedFields(intake);
            c.Intakes.Add(intake);
        }

        private static string DiagnosisFor(string concern) => concern switch
        {
            "Medical assistance" => "Hospital bill and prescribed maintenance medicines",
            "Burial / funeral assistance" => "Death of a household member; funeral expenses",
            "Educational assistance" => "School fees and supplies for the incoming term",
            "Livelihood loss" => "Loss of income source after closure of work",
            "Transportation assistance" => "Fare needed to reach treatment and return home",
            "Disaster-related assistance" => "Household affected by flooding",
            "Psychosocial support" => "Counseling and stress debriefing",
            _ => "Food insecurity in the household"
        };

        private void AddHistoryAndWork(Client c, User focal)
        {
            var steps = new List<CaseStatus> { CaseStatus.PendingDocuments };
            foreach (var s in EnumLabels.AllStatuses.Skip(1)) if (s <= c.Status) steps.Add(s);
            CaseStatus? prev = null;
            var at = c.RegisteredDate.AddHours(9);
            var spanDays = Math.Max(1, ((c.ClosedDate ?? c.ConfirmedDate ?? Anchor) - c.RegisteredDate).Days);
            for (var i = 0; i < steps.Count; i++)
            {
                var when = steps[i] switch
                {
                    CaseStatus.Confirmed when c.ConfirmedDate is { } d => d.AddHours(10),
                    CaseStatus.Closed when c.ClosedDate is { } d => d.AddHours(15),
                    _ => at.AddDays(spanDays * i / (double)steps.Count)
                };
                c.StatusHistory.Add(new CaseStatusHistory { FromStatus = prev, ToStatus = steps[i], ChangedById = focal.Id, ChangedByName = focal.Name, ChangedAt = when, Note = i == 0 ? "Client registered." : "Status updated." });
                prev = steps[i];
            }

            if (c.Status >= CaseStatus.Referred)
            {
                var earliestRef = (c.Intakes.FirstOrDefault()?.Visit.VisitDate ?? c.RegisteredDate.AddDays(3)).Date;
                var latestBound = (c.ClosedDate ?? Anchor).Date;
                var refDate = earliestRef.AddDays(_rnd.Next(2, 8));
                if (refDate > latestBound) refDate = latestBound;
                if (refDate < earliestRef) refDate = earliestRef;
                var office = Offices[Key(c) % Offices.Length];
                c.Referrals.Add(new Referral
                {
                    ReceivingOffice = office,
                    ReferralDate = refDate,
                    Notes = $"Referred for {c.Concern.ToLowerInvariant()} support; client brought completed requirements.",
                    CreatedById = focal.Id,
                    CreatedByName = focal.Name,
                    CreatedAt = refDate.AddHours(10)
                });
            }

            if (c.Status != CaseStatus.PendingDocuments)
            {
                var maxDate = (c.ClosedDate ?? Anchor).Date;
                var count = _rnd.Next(1, 4);
                for (var i = 0; i < count; i++)
                {
                    var commDate = c.RegisteredDate.AddDays(3 + i * 6);
                    if (commDate > maxDate) commDate = maxDate;
                    var type = (CommunicationType)((Key(c) + i) % 3);
                    c.Communications.Add(new Communication
                    {
                        Date = commDate, Type = type, RecordedById = focal.Id, RecordedByName = focal.Name,
                        CreatedAt = commDate.AddHours(11),
                        Notes = CommNote(c, type, i)
                    });
                }
                c.CaseNotes = CaseNote(c);
            }
        }

        /// <summary>Creates genuine multi-visit returning UNA scenarios (Visit 2+ linked chronologically).</summary>
        private async Task SeedReturningMultiVisitCasesAsync(User primaryFocal)
        {
            var targets = new[]
            {
                (_clients.First(c => c.AssignedFocalPersonId == primaryFocal.Id && c.Status == CaseStatus.Referred), IntakeWorkflowStatus.SubmittedForReview, true),
                (_clients.First(c => c.AssignedFocalPersonId == primaryFocal.Id && c.Status == CaseStatus.InProgress), IntakeWorkflowStatus.Draft, false),
                (_clients.First(c => c.AssignedFocalPersonId == primaryFocal.Id && c.Status == CaseStatus.Confirmed), IntakeWorkflowStatus.Reviewed, true),
                (_clients.First(c => c.AssignedFocalPersonId == primaryFocal.Id && c.Status == CaseStatus.Closed), IntakeWorkflowStatus.Reviewed, false)
            };

            var extraReferrals = new List<Referral>();
            var seq = 1;
            foreach (var (client, targetStatus, addSecondReferral) in targets)
            {
                var v1 = client.Intakes[0];
                var v1Date = (v1.Visit.VisitDate ?? client.RegisteredDate).Date;
                var upperDate = (client.ClosedDate ?? Anchor).Date;
                var v2Date = v1Date.AddDays(10) > upperDate ? upperDate : v1Date.AddDays(10);
                if (v2Date < v1Date) v2Date = v1Date;

                var v2 = new IntakeForm
                {
                    ClientId = client.Id,
                    IntakeCode = $"INT-{v2Date:yyyyMMdd}-{9000 + seq:0000}",
                    EncodedByUserId = primaryFocal.Id,
                    EncodedByName = primaryFocal.Name,
                    UpdatedAt = v2Date.AddHours(14),
                    Status = targetStatus,
                    IsCompleted = targetStatus != IntakeWorkflowStatus.Draft,
                    CompletedAt = targetStatus != IntakeWorkflowStatus.Draft ? v2Date.AddHours(15) : null,
                    SubmittedAt = targetStatus != IntakeWorkflowStatus.Draft ? v2Date.AddHours(15) : null,
                    ReviewedAt = targetStatus == IntakeWorkflowStatus.Reviewed ? v2Date.AddHours(17) : null,
                    ReviewedById = targetStatus == IntakeWorkflowStatus.Reviewed ? _admin.Id : null,
                    ReviewedByName = targetStatus == IntakeWorkflowStatus.Reviewed ? _admin.Name : null,
                    Visit = new VisitDetails
                    {
                        Office = v1.Visit.Office,
                        VisitDate = v2Date,
                        VisitTime = "14:00",
                        ClientType = "Returning",
                        Pcn = client.Pcn,
                        Program = "AICS",
                        ServiceLocation = "Onsite",
                        ModeOfVisit = "Walk-in",
                        LinkedFromVisitId = v1.Id
                    },
                    Information = new InformationSheet
                    {
                        Pcn = client.Pcn,
                        FirstName = v1.Information.FirstName,
                        MiddleName = v1.Information.MiddleName,
                        LastName = v1.Information.LastName,
                        Extension = v1.Information.Extension,
                        DateOfBirth = v1.Information.DateOfBirth,
                        BirthdateUnknown = v1.Information.BirthdateUnknown,
                        ReportedAge = v1.Information.ReportedAge,
                        Age = client.BirthdateUnknown ? client.Age : (IntakeCalculations.CompletedYears(v1.Information.DateOfBirth, v2Date) ?? v1.Information.Age),
                        Sex = v1.Information.Sex,
                        CivilStatus = v1.Information.CivilStatus,
                        Occupation = v1.Information.Occupation,
                        MonthlyIncome = v1.Information.MonthlyIncome,
                        CompleteAddress = v1.Information.CompleteAddress,
                        HouseNumberStreet = v1.Information.HouseNumberStreet,
                        Barangay = v1.Information.Barangay,
                        CityMunicipality = v1.Information.CityMunicipality,
                        ProvinceDistrict = v1.Information.ProvinceDistrict,
                        Region = v1.Information.Region,
                        MobileNumber = v1.Information.MobileNumber,
                        HasPreviousDswdAssistance = v1.PreviousAidEntries.Count > 0,
                        PreviousDswdAssistance = v1.PreviousAidEntries.Count > 0,
                        PreviousAssistanceCount = v1.PreviousAidEntries.Count > 0 ? v1.PreviousAidEntries.Count : null
                    },
                    Beneficiary = new BeneficiaryInfo
                    {
                        SameAsClient = v1.Beneficiary.SameAsClient,
                        FirstName = client.FirstName,
                        MiddleName = client.MiddleName,
                        LastName = client.LastName,
                        Extension = client.Extension,
                        DateOfBirth = client.DateOfBirth,
                        BirthdateUnknown = client.BirthdateUnknown,
                        ReportedAge = client.BirthdateUnknown ? client.Age : null,
                        Age = client.Age,
                        Sex = client.Sex,
                        CivilStatus = client.CivilStatus,
                        CompleteAddress = client.Address,
                        HouseNumberStreet = client.HouseNumberStreet,
                        Barangay = client.Barangay,
                        CityMunicipality = client.CityMunicipality,
                        ProvinceDistrict = client.ProvinceDistrict,
                        Region = client.Region,
                        MobileNumber = client.ContactNumber,
                        RelationshipToRepresentative = v1.Beneficiary.RelationshipToRepresentative
                    },
                    Purpose = new PurposeAssistance
                    {
                        Aics = true,
                        AicsPurpose = client.Concern,
                        PurposeOfAssistance = $"Follow-up {client.Concern.ToLowerInvariant()}",
                        ClientType = "Returning",
                        ClientSource = "Walk-in",
                        Mode = "Onsite",
                        IsMedicalCase = v1.Purpose.IsMedicalCase,
                        IsFuneralCase = v1.Purpose.IsFuneralCase,
                        Diagnosis = v1.Purpose.IsMedicalCase ? v1.Purpose.Diagnosis : "",
                        CauseOfDeath = v1.Purpose.IsFuneralCase ? v1.Purpose.CauseOfDeath : "",
                        AmountNeeded = 3500m,
                        OutrightCash = true,
                        ReferralService = addSecondReferral
                    },
                    Income = new IncomeResources
                    {
                        Employed = v1.Income.Employed,
                        EmployedCount = v1.Income.EmployedCount,
                        EmployedIncome = v1.Income.EmployedIncome,
                        SeasonalEmployee = v1.Income.SeasonalEmployee,
                        SeasonalWorkerCount = v1.Income.SeasonalWorkerCount,
                        SelfEmployed = v1.Income.SelfEmployed,
                        SelfEmployedIncome = v1.Income.SelfEmployedIncome,
                        CombinedFamilyIncome = v1.Income.CombinedFamilyIncome
                    },
                    Budget = new BudgetExpenses { MonthlyExpenses = v1.Budget.MonthlyExpenses, HasEmergencyFund = false },
                    Crisis = new CrisisSeverity { DiseaseDuration = "Recently diagnosed (3 months or less)", HadRecentCrisis = true, PreviousCrisis = true, Hospitalization = v1.Purpose.IsMedicalCase },
                    Support = new SupportSystems { Family = true },
                    External = new ExternalResources { PhilHealth = v1.Purpose.IsMedicalCase, NotApplicable = !v1.Purpose.IsMedicalCase },
                    SelfHelp = new SelfHelp { SoughtWorkOrExtraIncome = false, ContactedRelevantOrg = false },
                    Risks = new RiskFactors { HasVulnerableMember = v1.Risks.HasVulnerableMember, HasUnableToWorkMember = v1.Risks.HasUnableToWorkMember, HardToSecureEmployment = v1.Risks.HardToSecureEmployment },
                    SectorClass = new SectorClassification
                    {
                        Categories = new List<string>(v1.SectorClass.Categories),
                        TargetSectors = new List<string>(v1.SectorClass.TargetSectors),
                        Subcategories = new List<string>(v1.SectorClass.Subcategories),
                        BelowMinimumMonthlyIncome = v1.SectorClass.BelowMinimumMonthlyIncome,
                        DisabilityTypes = new List<string>(v1.SectorClass.DisabilityTypes),
                        ShowDisabilityTypes = v1.SectorClass.ShowDisabilityTypes
                    },
                    Assessment = new Assessment
                    {
                        ProblemPresented = $"Returning visit follow-up regarding {client.Concern.ToLowerInvariant()}.",
                        SocialWorkerAssessment = "Updated assessment recorded for returning visit without altering Visit 1 snapshot."
                    },
                    Plan = new AssistancePlan
                    {
                        CashRelief = true,
                        OnwardReferral = addSecondReferral,
                        ReferredToOffice = addSecondReferral ? Offices[(seq + 2) % Offices.Length] : "",
                        ReferralNotes = addSecondReferral ? $"Visit 2 follow-up referral for {client.Concern.ToLowerInvariant()}." : "",
                        Interviewer = primaryFocal.Name
                    },
                    Consent = new ConsentInfo
                    {
                        PrintedName = IntakeService.ConfirmedSignerPrintedName(v1.Information),
                        ConsentAcknowledged = targetStatus != IntakeWorkflowStatus.Draft,
                        VerificationMethod = targetStatus != IntakeWorkflowStatus.Draft ? "Signature" : "None",
                        SignedFormReference = targetStatus != IntakeWorkflowStatus.Draft ? $"FOXI-RET-{seq:0000}" : "",
                        InterviewerName = primaryFocal.Name,
                        InterviewerSignatureConfirmed = targetStatus != IntakeWorkflowStatus.Draft,
                        ReviewerName = targetStatus == IntakeWorkflowStatus.Reviewed ? _admin.Name : "",
                        ReviewerSignatureConfirmed = targetStatus == IntakeWorkflowStatus.Reviewed,
                        ReviewerSignedFormReference = targetStatus == IntakeWorkflowStatus.Reviewed ? $"FOXI-REV-R{seq:0000}" : ""
                    },
                    PreviousAidEntries = v1.PreviousAidEntries
                        .Select((p, idx) => new PreviousAidEntry { SortOrder = idx, Description = p.Description, DateReceived = p.DateReceived })
                        .ToList(),
                    SixMonthIncomes = v1.SixMonthIncomes
                        .Select(s6 => new SixMonthIncomeEntry { Order = s6.Order, Group = s6.Group, Category = s6.Category, IsSelected = s6.IsSelected, Amount = s6.Amount, OtherDescription = s6.OtherDescription })
                        .ToList()
                };

                IntakeService.ApplyCalculatedFields(v2);
                _db.IntakeForms.Add(v2);
                client.Intakes.Add(v2);
                await _db.SaveChangesAsync();

                if (addSecondReferral)
                {
                    var r2Date = v2Date.AddDays(1) > upperDate ? upperDate : v2Date.AddDays(1);
                    var r2 = new Referral
                    {
                        ClientId = client.Id,
                        IntakeFormId = v2.Id,
                        ReceivingOffice = Offices[(seq + 2) % Offices.Length],
                        ReferralDate = r2Date,
                        Notes = $"Visit 2 follow-up referral for {client.Concern.ToLowerInvariant()}.",
                        CreatedById = primaryFocal.Id,
                        CreatedByName = primaryFocal.Name,
                        CreatedAt = r2Date.AddHours(11)
                    };
                    extraReferrals.Add(r2);
                    client.Referrals.Add(r2);
                }
                seq++;
            }

            if (extraReferrals.Count > 0)
                await _db.SaveChangesAsync();
        }

        private string CommNote(Client c, CommunicationType type, int i) => (i % 3) switch
        {
            0 => $"{type} to confirm the household is ready to submit requirements for {c.Concern.ToLowerInvariant()}.",
            1 => $"{type} follow-up on the referral status; the office asked for one additional copy of the clinical or barangay certificate.",
            _ => $"{type} to inform the client of the schedule and the person to look for at the receiving office."
        };

        private string CaseNote(Client c) => c.Status switch
        {
            CaseStatus.ReadyForIntake => "Documents complete. Intake interview scheduled with the client.",
            CaseStatus.Referred => $"Referral endorsed. Waiting for the receiving office to release the {c.Concern.ToLowerInvariant()} support.",
            CaseStatus.InProgress => $"Services ongoing; client is cooperating and attends scheduled follow-ups for {c.Concern.ToLowerInvariant()}.",
            CaseStatus.Confirmed => "Receiving office confirmed release of assistance. Awaiting final review before closure.",
            _ => "Assistance received and confirmed with the receiving office. Case closed after final home contact."
        };

        private string Remarks(Client c)
        {
            var office = Offices[Key(c) % Offices.Length];
            var amount = (2 + Key(c) % 9) * 1000;
            var hours = c.ServiceHours.ToString("0.#");
            var calls = Math.Max(1, c.Communications.Count);
            var closed = c.Status == CaseStatus.Closed;

            var core = c.Concern switch
            {
                "Medical assistance" => ((c.Age + Key(c)) % 3) switch
                {
                    0 => $"Facilitated guarantee letter and medicine assistance worth P{amount:N0} through the {office}; the client completed the hospital billing requirements.",
                    1 => $"Assisted the client in securing the medical abstract and endorsed the case to the {office}; laboratory and medicine costs were covered up to P{amount:N0}.",
                    _ => $"Coordinated the PhilHealth balance and hospital social service review; the client received P{amount:N0} for maintenance medicines."
                },
                "Burial / funeral assistance" => (Key(c) % 2 == 0)
                    ? $"Processed burial assistance of P{amount:N0} after verifying the death certificate; the family received the cash at the {office}."
                    : $"Guided the family in completing funeral requirements and coordinated release of P{amount:N0} with the {office}.",
                "Food assistance" => (Key(c) % 2 == 0)
                    ? $"Household received food packs and rice assistance for {1 + c.Age % 3} month(s) after the barangay indigency certificate was validated."
                    : $"Linked the family to the community food program through the {office}; follow-up confirmed regular distribution.",
                "Educational assistance" =>
                    $"Secured educational assistance of P{amount:N0} for school fees and supplies; enrollment was confirmed with the school before release.",
                "Livelihood loss" =>
                    $"Assessed the loss of income and referred the client to the {office} for livelihood training; a starter-support grant of P{amount:N0} was released.",
                "Transportation assistance" =>
                    $"Provided fare assistance of P{amount:N0} so the client could reach treatment and return home safely; endorsement was coordinated with the {office}.",
                "Disaster-related assistance" =>
                    $"Verified flood damage with the barangay and released emergency assistance of P{amount:N0}; hygiene kits were also distributed to the household.",
                _ => $"Delivered counseling and psychosocial first aid sessions and linked the client to the {office} for continued support."
            };

            var tail = closed
                ? $" The case was closed after final contact; {hours} service hours and {calls} client contact(s) were recorded."
                : $" Release is confirmed and the case awaits closure; {hours} service hours so far with {calls} client contact(s).";
            return core + tail;
        }

        private static bool InPeriod(Client c, DateTime start, DateTime end)
        {
            if (c.Status is not (CaseStatus.Confirmed or CaseStatus.Closed)) return false;
            var d = c.ClosedDate ?? c.ConfirmedDate;
            return d >= start && d < end;
        }

        private void SeedReports(List<User> focals)
        {
            var rosaPlan = new (string, ReportStatus)[]
            {
                ("January 2025", ReportStatus.Approved), ("February 2025", ReportStatus.Approved), ("March 2025", ReportStatus.Approved),
                ("April 2025", ReportStatus.Approved), ("May 2025", ReportStatus.Approved), ("June 2025", ReportStatus.Approved),
                ("July 2025", ReportStatus.Approved), ("August 2025", ReportStatus.Submitted), ("September 2025", ReportStatus.Draft),
                ("Q1 2025", ReportStatus.Approved), ("Q2 2025", ReportStatus.Approved), ("Q3 2025", ReportStatus.Submitted)
            };
            var plans = new Dictionary<int, (string, ReportStatus)[]>
            {
                [0] = rosaPlan,
                [1] = new[] { ("July 2025", ReportStatus.Approved), ("August 2025", ReportStatus.Submitted), ("September 2025", ReportStatus.Draft) },
                [2] = new[] { ("July 2025", ReportStatus.Approved), ("August 2025", ReportStatus.Approved), ("September 2025", ReportStatus.Submitted) },
                [3] = new[] { ("July 2025", ReportStatus.Submitted), ("August 2025", ReportStatus.Draft), ("September 2025", ReportStatus.Draft) },
                [4] = new[] { ("July 2025", ReportStatus.Approved), ("August 2025", ReportStatus.Approved), ("September 2025", ReportStatus.Approved), ("Q3 2025", ReportStatus.Approved) },
            };

            for (var fi = 0; fi < focals.Count; fi++)
            {
                var focal = focals[fi];
                foreach (var (period, status) in plans[fi])
                {
                    ReportPeriods.TryParse(period, out var type, out var start, out var end);
                    var mine = _clients.Where(c => c.AssignedFocalPersonId == focal.Id && InPeriod(c, start, end))
                        .OrderBy(c => c.FullName).ToList();
                    if (mine.Count == 0) continue;

                    var submitted = end.AddDays(2);
                    var report = new AccomplishmentReport
                    {
                        FocalPersonId = focal.Id, FocalPersonName = focal.Name, Sector = focal.Sector!, Period = period, Type = type,
                        TotalClients = mine.Count, TotalServiceHours = Math.Round(mine.Sum(c => c.ServiceHours), 2),
                        ClosedCases = mine.Count(c => c.Status == CaseStatus.Closed), Status = status,
                        CreatedAt = end.AddDays(-3), UpdatedAt = status == ReportStatus.Draft ? end.AddDays(-1) : submitted,
                        OverallRemarks = status == ReportStatus.Draft && period.StartsWith("September") && fi == 0
                            ? "" : OverallRemarks(period, mine, type),
                        SubmittedAt = status == ReportStatus.Draft ? null : submitted,
                        ApprovedAt = status == ReportStatus.Approved ? submitted.AddDays(2) : null,
                        ApprovedById = status == ReportStatus.Approved ? _admin.Id : null,
                        ApprovedByName = status == ReportStatus.Approved ? _admin.Name : null
                    };
                    report.Clients = mine.Select(c => new AccomplishmentReportClient
                    {
                        SourceClientId = c.Id, ClientName = c.FullName, Sector = c.Sector, Concern = c.Concern,
                        StatusAtSubmission = c.Status, RegisteredDate = c.RegisteredDate, ServiceHours = c.ServiceHours,
                        Remarks = c.AccomplishmentRemarks
                    }).ToList();
                    _db.Reports.Add(report);
                }
            }
        }

        private static string OverallRemarks(string period, List<Client> clients, ReportType type)
        {
            var hours = clients.Sum(c => c.ServiceHours);
            var closed = clients.Count(c => c.Status == CaseStatus.Closed);
            var top = clients.GroupBy(c => c.Concern).OrderByDescending(g => g.Count()).First().Key.ToLowerInvariant();
            var scope = type == ReportType.Quarterly ? "this quarter" : "this month";
            return $"For {period}, {clients.Count} client(s) were served with {hours:0.#} service hours, mostly for {top}. " +
                   $"{closed} case(s) were closed {scope}, and the remaining confirmed cases are being monitored until closure. " +
                   "Coordination with receiving offices was timely, and all client remarks reflect confirmed releases of assistance.";
        }

        private void SeedAudit(List<User> focals)
        {
            var byId = focals.ToDictionary(f => f.Id);
            void Add(DateTime ts, User? u, string action, string entity, object id, string desc, string? clientId = null, string? prev = null, string? next = null) =>
                _db.AuditEntries.Add(new AuditEntry
                {
                    Timestamp = ts, UserId = u?.Id, UserName = u?.Name ?? "Anonymous",
                    Role = u is null ? "Unknown" : RoleCatalog.RoleNameFor(u.RoleId), Action = action, EntityType = entity, EntityId = id.ToString()!,
                    Description = desc, ClientId = clientId, PreviousState = prev, NewState = next
                });

            foreach (var c in _clients)
            {
                var focal = byId[c.AssignedFocalPersonId];
                Add(c.CreatedAt, focal, AuditActions.ClientCreated, "Client", c.Id, $"Registered client {{client}} under sector '{c.Sector}'.", c.Id, null, CaseStatus.PendingDocuments.Label());
                foreach (var h in c.StatusHistory.Where(h => h.FromStatus != null))
                    Add(h.ChangedAt, focal, h.ToStatus == CaseStatus.Closed ? AuditActions.CaseClosed : AuditActions.StatusTransition, "Client", c.Id,
                        $"Case for {{client}} moved from {h.FromStatus!.Value.Label()} to {h.ToStatus.Label()}.", c.Id, h.FromStatus.Value.Label(), h.ToStatus.Label());
                foreach (var r in c.Referrals)
                    Add(r.CreatedAt, focal, AuditActions.ReferralCreated, "Referral", r.Id, $"Referred {{client}} to {r.ReceivingOffice}.", c.Id);
                foreach (var intake in c.Intakes)
                {
                    if (intake.SubmittedAt is { } subAt)
                        Add(subAt, focal, AuditActions.IntakeCompleted, "Intake", intake.Id, $"Submitted intake {intake.IntakeCode} for review for {{client}}.", c.Id, IntakeWorkflowStatus.Draft.Label(), IntakeWorkflowStatus.SubmittedForReview.Label());
                    if (intake.ReviewedAt is { } revAt)
                        Add(revAt, _admin, AuditActions.IntakeReviewed, "Intake", intake.Id, $"Reviewed intake {intake.IntakeCode} for {{client}}.", c.Id, IntakeWorkflowStatus.SubmittedForReview.Label(), IntakeWorkflowStatus.Reviewed.Label());
                }
                foreach (var m in c.Communications)
                    Add(m.CreatedAt, focal, AuditActions.CommunicationCreated, "Client", c.Id, $"Recorded a {m.Type.Label()} communication for {{client}}.", c.Id);
            }

            foreach (var r in _db.Reports.Local)
            {
                var focal = byId[r.FocalPersonId];
                Add(r.CreatedAt, focal, AuditActions.DraftCreated, "Report", r.Id, $"{AuditActions.DraftCreated}: {r.Period} ({r.TotalClients} clients, {r.TotalServiceHours:0.##} service hours).", null, null, ReportStatus.Draft.Label());
                if (r.SubmittedAt is { } s)
                    Add(s, focal, AuditActions.ReportSubmitted, "Report", r.Id, $"{AuditActions.ReportSubmitted}: {r.Period} ({r.TotalClients} clients, {r.TotalServiceHours:0.##} service hours).", null, ReportStatus.Draft.Label(), ReportStatus.Submitted.Label());
                if (r.ApprovedAt is { } a)
                    Add(a, _admin, AuditActions.ReportApproved, "Report", r.Id, $"Approved the {r.Period} report of {r.FocalPersonName}.", null, ReportStatus.Submitted.Label(), ReportStatus.Approved.Label());
            }

            foreach (var f in focals)
                Add(Anchor.AddMonths(-10), _admin, AuditActions.FocalAssigned, "User", f.Id, $"Assigned {f.Name} to sector '{f.Sector}'.", null, "(none)", f.Sector);
        }
    }
}
