using SeemanchalOutreach.Api.Services;
using SeemanchalOutreach.Domain.Entities;
using Xunit;

namespace SeemanchalOutreach.Tests
{
    /// <summary>Camp sheets record complaints in words; each should land in the department that would see the person.</summary>
    public class ComplaintGroupTests
    {
        [Fact]
        public void Typed_complaints_find_their_department()
        {
            var cases = new (string Typed, string Dept)[]
            {
                ("Urine", "Urology"), ("Urine frequency", "Urology"), ("Urine incontinence", "Urology"),
                ("SOB", "Pulmonology"), ("Cough SOB", "Pulmonology"), ("Cough and Tonsiele", "Pulmonology"), ("Elargy, cough", "Pulmonology"),
                ("Chest pain", "Cardiology"), ("Lypoma", "General Surgery"), ("Post G.B back pain", "General Surgery"),
                ("Pain abdomen", "Gastroenterology"), ("Pain at lower abdomen", "Gastroenterology"), ("Loss of appetie", "Gastroenterology"),
                ("Lower limb pain", "Orthopaedics"), ("Leg pain", "Orthopaedics"), ("Weakness, back pain", "Orthopaedics"),
                ("Lower limb pain, vomating", "Gastroenterology"), ("Whole body swelling", "Nephrology"), ("Fungus infection", "Dermatology"),
                ("Headache", "General Medicine"), ("Weakness", "General Medicine"), ("Weakness and fever", "General Medicine"), ("Fever", "General Medicine"),
                ("HTM", "General Medicine"), ("Pain", "General Medicine"), ("White discharge", "Obstetrics & Gynaecology"),
            };
            foreach (var (typed, dept) in cases) Assert.Equal($"{typed} → {dept}", $"{typed} → {DiseaseRegister.DeptOfText(typed)}");
        }

        [Fact]
        public void Nothing_recognisable_stays_unmatched()
        {
            Assert.Equal(DiseaseRegister.NoDept, DiseaseRegister.DeptOfText("xyz"));
            Assert.Equal(DiseaseRegister.NoDept, DiseaseRegister.DeptOfText(""));
            // Short words match whole words only: "year" is not an ear problem, "gastric" is not "gas".
            Assert.Equal(DiseaseRegister.NoDept, DiseaseRegister.DeptOfText("one year"));
        }

        [Fact]
        public void Known_conditions_keep_their_department()
        {
            var r = new DiseaseRecord { ConditionCode = "cataract", Disease = "Cataract" };
            Assert.Equal("Ophthalmology", DiseaseRegister.DeptOf(r));
            Assert.Equal("Urine problem", DiseaseRegister.GroupOf(new DiseaseRecord { Disease = "Urine frequency" }));
        }

        [Fact]
        public void Departments_add_up_people_with_places()
        {
            var rows = new List<DiseaseRecord>
            {
                new() { Disease = "Urine", Sex = "M", AgeBand = "60+", Block = "Kadwa", Count = 1 },
                new() { Disease = "Urine frequency", Sex = "F", AgeBand = "45-59", Block = "Kadwa", Count = 2 },
                new() { Disease = "Headache", Sex = "F", AgeBand = "30-44", Block = "Barsoi", Count = 1 },
            };
            var deps = System.Text.Json.JsonSerializer.Serialize(DiseaseRegister.Departments(rows));
            Assert.Contains("\"dept\":\"Urology\",\"n\":3,\"women\":2,\"men\":1,\"over45\":3", deps);
            Assert.Contains("\"dept\":\"General Medicine\",\"n\":1", deps);
        }
    }
}

namespace SeemanchalOutreach.Tests
{
    /// <summary>The analyst's camp plan is built from facts worked out in code, and may only name agents who exist.</summary>
    public class AnalystSpecificsTests
    {
        [Fact]
        public void Plan_facts_name_block_department_places_and_readings()
        {
            var rows = new List<DiseaseRecord>();
            for (int i = 0; i < 4; i++) rows.Add(new DiseaseRecord { Disease = "Urine", Sex = "M", AgeBand = "60+", Block = "Kadwa", Panchayat = "Sonaili", Count = 1, BpSystolic = 150 + i, BpDiastolic = 90 });
            rows.Add(new DiseaseRecord { Disease = "Headache", Sex = "F", AgeBand = "30-44", Block = "Kadwa", Panchayat = "Kadwa", Count = 1, BpSystolic = 120, BpDiastolic = 80, Spo2 = 92 });
            var json = System.Text.Json.JsonSerializer.Serialize(SeemanchalOutreach.Api.Services.DiseaseRegister.PlanFacts(rows));
            Assert.Contains("\"block\":\"Kadwa\",\"dept\":\"Urology\",\"people\":4", json);
            Assert.Contains("\"panchayats\":[\"Sonaili 4\"]", json);
            Assert.Contains("\"withHighBp\":4", json);
            Assert.Contains("\"highBp\":4", json);
            Assert.Contains("\"lowSpo2\":1", json);
            Assert.Contains("\"highBpPanchayats\":[\"Sonaili 4\"]", json);
            Assert.DoesNotContain("General Medicine", json); // one headache is below the minimum of 3
        }

        [Fact]
        public void Made_up_field_agents_become_unassigned()
        {
            var result = System.Text.Json.Nodes.JsonNode.Parse("""{"plan":[{"owner":"Field Agent Ramesh Kumar"},{"owner":"Field agent Md Asif"},{"owner":"Marketing Manager"},{"owner":"Field Agent Sita"}]}""")!.AsObject();
            SeemanchalOutreach.Api.Services.AnalystAgent.KeepOwnersReal(result, new[] { "Md Asif Alam", "Rahul" });
            var owners = result["plan"]!.AsArray().Select(x => x!["owner"]!.GetValue<string>()).ToList();
            Assert.Equal(new List<string> { "Field agent (to assign)", "Field agent Md Asif", "Marketing Manager", "Field agent (to assign)" }, owners);
        }
    }
}
