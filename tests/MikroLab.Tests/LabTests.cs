using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using MikroLab.Core.Assembler;
using MikroLab.Core.Cpu;
using MikroLab.Core.Machine;
using MikroLab.Presentation;

namespace MikroLab.Tests
{
    /// <summary>
    /// Laboratory catalogue integrity and the UI-independent checker: every
    /// deterministic lab must reproduce its reference A, DE and memory cells.
    /// </summary>
    public static class LabTests
    {
        private static int _passed;

        public static void RunAll()
        {
            Console.WriteLine("[TEST SUITE] LabTests (catalogue, expected results, auto-check)");
            _passed = 0;

            Test_Catalogue_IsContiguousAndUnique();
            Test_DeterministicLabs_MatchExpectations();
            Test_InteractiveLabs_HaveSimulatedReferences();
            Test_Check_ReportsMismatch();
            Test_Lab1_RegisterExpectation();
            Test_Lab1_SurvivesResetWithoutReassemble();
            Test_Lab3_RequiresExtendedProfile();
            Test_LabProfiles_MatchCatalogMapping();

            Console.WriteLine($"  All LabTests PASSED ({_passed} tests).\n");
        }

        private static void Assert(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("Assertion failed: " + message);
        }

        private static void Pass(string name)
        {
            _passed++;
            Console.WriteLine("  [PASS] " + name);
        }

        private static void Test_Catalogue_IsContiguousAndUnique()
        {
            LabDefinition[] labs = LabCatalog.All;
            Assert(labs.Length == 7, "catalogue must contain seven works");

            var titles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var samples = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < labs.Length; i++)
            {
                Assert(labs[i].Number == "Лаб. " + (i + 1), "lab numbers must be contiguous: " + labs[i].Number);
                Assert(!string.IsNullOrWhiteSpace(labs[i].Title), "lab title must not be empty");
                Assert(!string.IsNullOrWhiteSpace(labs[i].Summary), "lab summary must not be empty");
                Assert(titles.Add(labs[i].Title), "lab titles must be unique: " + labs[i].Title);
                Assert(samples.Add(labs[i].SampleName), "lab samples must be unique: " + labs[i].SampleName);
                Assert(SampleLibrary.All.Length > 0, "sample library must not be empty");
                Assert(FindSample(labs[i].SampleName) != null,
                    "lab sample must exist in the library: " + labs[i].SampleName);
            }

            Assert(labs[2].Title == "Логические операции", "lab 3 must be «Логические операции»");
            Assert(labs[3].Title == "Циклы", "lab 4 must be «Циклы»");
            Assert(labs[4].Title == "Порты ВВ55", "lab 5 must be «Порты ВВ55»");
            Assert(labs[5].Title == "Аналоговый датчик", "lab 6 must be the analog lab");
            Assert(labs[6].Title == "Матричная клавиатура", "lab 7 must be the keyboard lab");

            Pass("seven unique labs with clean numbering and sample links");
        }

        private static void Test_DeterministicLabs_MatchExpectations()
        {
            for (int i = 0; i < 4; i++)
            {
                LabDefinition lab = LabCatalog.All[i];
                MachineSnapshot snapshot = RunSample(lab.SampleName, LabCatalog.ProfileForNumber(i + 1));

                LabCheckResult result = LabCheck.Evaluate(lab, snapshot);
                Assert(result.IsDefined, "deterministic lab must define a reference: " + lab.Title);
                Assert(result.Passed,
                    "lab reference must match the sample result: " + lab.Title +
                    " · " + string.Join(" | ", result.Details));
            }

            Pass("labs 1–4 reproduce their A, DE and memory references");
        }

        private static void Test_InteractiveLabs_HaveSimulatedReferences()
        {
            for (int i = 4; i < LabCatalog.All.Length; i++)
            {
                LabDefinition lab = LabCatalog.All[i];
                Assert(!lab.Expectation.IsEmpty, "device lab must define a reference for its simulated bench state: " + lab.Title);

                MachineSnapshot snapshot = RunDeviceSample(lab, i + 1);
                LabCheckResult result = LabCheck.Evaluate(lab, snapshot);
                Assert(result.IsDefined, "device lab check must be defined: " + lab.Title);
                Assert(result.Passed,
                    "device lab must pass under its simulated inputs: " + lab.Title +
                    " · " + string.Join(" | ", result.Details));
            }

            Pass("labs 5–7 pass against their simulated device references");
        }

        private static MachineSnapshot RunDeviceSample(LabDefinition lab, int number)
        {
            SampleProgram sample = FindSample(lab.SampleName);
            Assert(sample != null, "sample not found: " + sample.Name);

            AssembleResult result = I8080Assembler.Assemble(sample.Code, 0x8000);
            Assert(result.Success, "sample must assemble: " + sample.Name);

            var machine = new Machine(profile: LabCatalog.ProfileForNumber(number));
            for (int address = 0x8000; address <= 0x83FF; address++)
            {
                machine.Memory.WriteByte((ushort)address, 0);
            }
            foreach (AssembledChunk chunk in result.Chunks)
            {
                for (int j = 0; j < chunk.Data.Length; j++)
                {
                    machine.Memory.WriteByte((ushort)(chunk.Address + j), chunk.Data[j]);
                }
            }
            machine.Cpu.State.PC = result.StartAddress;
            machine.Cpu.State.SP = 0x83F0;

            // Same deterministic bench state as CLI `lab`: SA1+SA3 on,
            // ADC channel 2 at 5.0V, keyboard key (row 1, column 2) held.
            switch (number)
            {
                case 5:
                    machine.Ppi.Tumbler1 = true;
                    machine.Ppi.Tumbler3 = true;
                    break;
                case 6:
                    machine.Analog.SetChannel(2, 5.0);
                    break;
                case 7:
                    var keyboard = new MikroLab.Core.Devices.MatrixKeyboard(4, 4);
                    keyboard.SetKey(1, 2, true);
                    machine.Ppi.Keyboard = keyboard;
                    break;
            }

            // Labs 5 and 6 are infinite IN/OUT loops: step a bounded budget
            // and inspect the settled port state. Lab 7 halts on HLT.
            for (int step = 0; step < 5000; step++)
            {
                if (!machine.Step()) break;
            }

            return machine.Capture();
        }

        private static void Test_Check_ReportsMismatch()
        {
            LabDefinition lab = LabCatalog.All[0];
            var memory = new byte[0x10000];
            memory[0x8201] = 0x22;
            memory[0x8202] = 0x11;

            var snapshot = new MachineSnapshot
            {
                A = 0x00,
                D = 0x00,
                E = 0x00,
                Memory = memory
            };

            LabCheckResult result = LabCheck.Evaluate(lab, snapshot);
            Assert(result.IsDefined, "lab 1 must have a reference");
            Assert(!result.Passed, "wrong A/DE must fail the check");
            Assert(result.Details.Any(detail => detail.Contains("ОШИБКА") && detail.Contains("A")),
                "mismatch details must name the failing register");
            Assert(result.Details.Any(detail => detail.Contains("ОШИБКА") && detail.Contains("DE")),
                "mismatch details must name DE");

            Pass("checker reports register mismatches");
        }

        private static void Test_Lab1_RegisterExpectation()
        {
            LabDefinition lab = LabCatalog.All[0];
            Assert(lab.Expectation.A == 0x11, "lab 1 must expect A=11h");
            Assert(lab.Expectation.DE == 0x5555, "lab 1 must expect DE=5555h");
            Assert(lab.Expectation.Memory.Count == 2, "lab 1 must check two memory cells");

            MachineSnapshot snapshot = RunSample(lab.SampleName);
            Assert(snapshot.A == 0x11, "sample must leave A=11h");
            Assert((ushort)((snapshot.D << 8) | snapshot.E) == 0x5555, "sample must leave DE=5555h");
            Assert(snapshot.Memory[0x8201] == 0x22, "sample must store 22h at 8201h");
            Assert(snapshot.Memory[0x8202] == 0x11, "sample must store 11h at 8202h");

            Pass("lab 1 reference matches the register sample");
        }

        private static void Test_Lab1_SurvivesResetWithoutReassemble()
        {
            SampleProgram sample = FindSample(LabCatalog.All[0].SampleName);
            Assert(sample != null, "lab 1 sample must exist");

            AssembleResult result = I8080Assembler.Assemble(sample.Code, 0x8000);
            Assert(result.Success, "lab 1 sample must assemble");

            var machine = new Machine(profile: CpuProfile.Extended);
            for (int address = 0x8000; address <= 0x83FF; address++)
            {
                machine.Memory.WriteByte((ushort)address, 0);
            }
            foreach (AssembledChunk chunk in result.Chunks)
            {
                for (int i = 0; i < chunk.Data.Length; i++)
                {
                    machine.Memory.WriteByte((ushort)(chunk.Address + i), chunk.Data[i]);
                }
            }
            machine.Cpu.State.PC = result.StartAddress;
            machine.Cpu.State.SP = 0x83F0;

            using var session = new MachineSession(machine);
            session.ThrottleLikeOriginal = false;
            session.InstructionsPerSlice = 500;

            // The sample must not write into its own code, otherwise a soft
            // reset (which does not reassemble) would execute corrupted bytes.
            for (int pass = 0; pass < 2; pass++)
            {
                if (pass > 0)
                {
                    // Mimic MachineHost.Reset: soft reset, then restore the
                    // profile entry point and stack without reassembling.
                    session.Reset(ResetKind.Soft);
                    machine.Cpu.State.PC = result.StartAddress;
                    machine.Cpu.State.SP = 0x83F0;
                }

                session.Run();
                var watch = Stopwatch.StartNew();
                while (session.State != RunState.Halted && watch.ElapsedMilliseconds < 3000)
                {
                    Thread.Sleep(1);
                }

                Assert(session.State == RunState.Halted, "lab 1 must halt on pass " + (pass + 1));
                MachineSnapshot snapshot = session.CaptureSnapshot();
                Assert(snapshot.A == 0x11, "lab 1 A=11h must survive reset, pass " + (pass + 1));
                Assert(snapshot.Memory[0x8201] == 0x22, "lab 1 [8201h]=22h must survive reset, pass " + (pass + 1));
                Assert(snapshot.Memory[0x8202] == 0x11, "lab 1 [8202h]=11h must survive reset, pass " + (pass + 1));
            }

            Assert(machine.Memory.ReadByte(0x8000) == result.Image[0x8000],
                "lab 1 must not overwrite its own first instruction at 8000h");

            Pass("lab 1 sample survives a soft reset without reassembly");
        }

        private static void Test_Lab3_RequiresExtendedProfile()
        {
            LabDefinition lab = LabCatalog.All[2];
            Assert(lab.Title == "Логические операции", "lab 3 must be the logic lab");

            // Legacy reproduces the historical CPU and lacks ANI/ORI/XRI, so the
            // logic lab cannot pass there; the UI therefore opens labs in Extended.
            MachineSnapshot legacy = RunSample(lab.SampleName, CpuProfile.Legacy);
            LabCheckResult legacyResult = LabCheck.Evaluate(lab, legacy);
            Assert(!legacyResult.Passed, "lab 3 must not pass under Legacy (ANI/ORI/XRI unsupported)");

            MachineSnapshot extended = RunSample(lab.SampleName, CpuProfile.Extended);
            LabCheckResult extendedResult = LabCheck.Evaluate(lab, extended);
            Assert(extendedResult.Passed,
                "lab 3 must pass under Extended · " + string.Join(" | ", extendedResult.Details));

            Pass("lab 3 requires the Extended profile (Legacy lacks ANI/ORI/XRI)");
        }

        private static void Test_LabProfiles_MatchCatalogMapping()
        {
            Assert(LabCatalog.ProfileForNumber(1) == CpuProfile.Legacy, "lab 1 must default to Legacy");
            Assert(LabCatalog.ProfileForNumber(2) == CpuProfile.Legacy, "lab 2 must default to Legacy");
            Assert(LabCatalog.ProfileForNumber(3) == CpuProfile.Extended, "lab 3 must default to Extended (ANI/ORI/XRI)");
            Assert(LabCatalog.ProfileForNumber(4) == CpuProfile.Legacy, "lab 4 must default to Legacy");
            Assert(LabCatalog.ProfileForNumber(5) == CpuProfile.Extended, "lab 5 must default to Extended");
            Assert(LabCatalog.ProfileForNumber(6) == CpuProfile.Extended, "lab 6 must default to Extended");
            Assert(LabCatalog.ProfileForNumber(7) == CpuProfile.Extended, "lab 7 must default to Extended");

            for (int i = 0; i < LabCatalog.All.Length; i++)
            {
                Assert(LabCatalog.ProfileFor(LabCatalog.All[i]) == LabCatalog.ProfileForNumber(i + 1),
                    "ProfileFor must parse the lab number from its label: " + LabCatalog.All[i].Number);
                Assert(LabCatalog.FindBySampleName(LabCatalog.All[i].SampleName) == LabCatalog.All[i],
                    "FindBySampleName must resolve every catalog sample");
            }

            Pass("catalog profile mapping matches lab numbers");
        }

        private static SampleProgram FindSample(string name)
        {
            foreach (SampleProgram sample in SampleLibrary.All)
            {
                if (string.Equals(sample.Name, name, StringComparison.OrdinalIgnoreCase)) return sample;
            }
            return null;
        }

        private static MachineSnapshot RunSample(string sampleName, CpuProfile profile = CpuProfile.Extended)
        {
            SampleProgram sample = FindSample(sampleName);
            Assert(sample != null, "sample not found: " + sampleName);

            AssembleResult result = I8080Assembler.Assemble(sample.Code, 0x8000);
            Assert(result.Success, "sample must assemble: " + sampleName);

            var machine = new Machine(profile: profile);
            // Match MachineHost.Assemble: a fresh program starts with a clean
            // register bank, so DE is zero for labs that never touch it.
            for (int address = 0x8000; address <= 0x83FF; address++)
            {
                machine.Memory.WriteByte((ushort)address, 0);
            }
            foreach (AssembledChunk chunk in result.Chunks)
            {
                for (int i = 0; i < chunk.Data.Length; i++)
                {
                    machine.Memory.WriteByte((ushort)(chunk.Address + i), chunk.Data[i]);
                }
            }
            machine.Cpu.State.PC = result.StartAddress;
            machine.Cpu.State.SP = 0x83F0;

            using var session = new MachineSession(machine);
            session.ThrottleLikeOriginal = false;
            session.InstructionsPerSlice = 500;
            session.Run();

            var watch = Stopwatch.StartNew();
            while (session.State != RunState.Halted && watch.ElapsedMilliseconds < 3000)
            {
                Thread.Sleep(1);
            }

            Assert(session.State == RunState.Halted, "sample must halt: " + sampleName);
            return session.CaptureSnapshot();
        }
    }
}
