using Seraph.Application;
using Seraph.Core.Framework;
using Seraph.Core.Simulation;
using Seraph.Core.State;
using System.Text.Json;

internal static class WarmWeatherChecks
{
    internal static void Run()
    {
        var profile = BodyProfile.Default;
        var kernel = new SimulationKernel(profile);
        var config = new SeraphServerConfig();
        var sunny = new EnvironmentSample { AirTemperatureC = 27, RadiantTemperatureC = 27,
            ClothingInsulationClo = 0, ClothingEvaporativeResistanceM2PaPerW = 1,
            RelativeHumidity = .65, AbsorbedSolarPowerW = config.SolarPowerWAtFullExposure };
        var frame = new FrameworkState();

        (BodyState Body, double Peak, bool HeatStress) Simulate(BodyState body, EnvironmentSample environment,
            double power, int hours = 4)
        {
            var peak = body.CoreTemperatureC;
            var stressed = false;
            for (var t = 0; t < hours * 3600; t += 8)
            {
                var step = kernel.Advance(body, environment, new() { ActivityPowerW = power }, 8);
                if (!step.Accepted) throw new Exception(step.Error);
                if (Math.Abs(step.Diagnostics.HeatBalanceResidualJ) > 1e-6
                    || Math.Abs(step.Diagnostics.TotalWaterBalanceResidualL) > 1e-9)
                    throw new Exception("Warm-weather heat or water balance failed.");
                body = step.State;
                peak = Math.Max(peak, body.CoreTemperatureC);
                stressed |= ClinicalEffects.HeatStress(frame, body, profile);
            }
            return (body, peak, stressed);
        }

        var initial = BodyState.Create(profile);
        var idle = Simulate(initial, sunny, 0);
        var walk = Simulate(initial, sunny, Exertion.MovementPowerW(ExertionKind.Walking));
        var idleLoss = initial.BodyWaterL - idle.Body.BodyWaterL;
        var walkLoss = initial.BodyWaterL - walk.Body.BodyWaterL;
        Console.WriteLine($"Four game hours at 27 C in full sun: idle peak {idle.Peak:F2} C, {idleLoss:F2} L lost; walking peak {walk.Peak:F2} C, {walkLoss:F2} L lost.");
        if (idle.HeatStress || walk.HeatStress || idle.Peak > 38 || walk.Peak > 38.5 || idleLoss > 1 || walkLoss > 2)
            throw new Exception("Ordinary warm-weather activity caused excessive heating or water loss.");
        var dressed = sunny with { ClothingInsulationClo = .6, ClothingEvaporativeResistanceM2PaPerW = 15 };
        var dressedWalk = Simulate(initial, dressed, Exertion.MovementPowerW(ExertionKind.Walking));
        var jog = Simulate(initial, dressed, Exertion.MovementPowerW(ExertionKind.Jogging), 1);
        var mining = Simulate(initial, EnvironmentSample.Neutral, Exertion.PowerW(ExertionKind.Mining), 1);
        var lowWaterWalk = Simulate(initial with { BodyWaterL = profile.ReferenceBodyWaterL - 7.3 },
            EnvironmentSample.Neutral, Exertion.MovementPowerW(ExertionKind.Walking), 1);
        Console.WriteLine($"0.6 clo, still air: 27 C full sun walking (4 h) {dressedWalk.Peak:F2} C, jogging (1 h) {jog.Peak:F2} C; "
            + $"20 C mining (1 h) {mining.Peak:F2} C, low-water walk (1 h) {lowWaterWalk.Peak:F2} C.");
        if (dressedWalk.Peak > 38.5 || initial.BodyWaterL - dressedWalk.Body.BodyWaterL > 2
            || jog.Peak > 39 || mining.Peak > 39 || lowWaterWalk.HeatStress)
            throw new Exception("Clothed exercise in mild weather caused excessive heating, water loss or a spurious warning.");
        var recovered = Simulate(initial with { CoreTemperatureC = 39.8, SkinTemperatureC = 37,
            BodyWaterL = profile.ReferenceBodyWaterL - 7.3 }, sunny with { AbsorbedSolarPowerW = 0 }, 0);
        if (ClinicalEffects.HeatStress(frame, recovered.Body, profile))
            throw new Exception("Rest in shade failed to settle existing heat stress.");
        var hot = Simulate(initial, sunny with { AirTemperatureC = 40, RadiantTemperatureC = 40,
            RelativeHumidity = .90 }, Exertion.PowerW(ExertionKind.Mining));
        if (!hot.HeatStress) throw new Exception("Humid heat and sustained heavy work lost their heat risk.");

        // Full midday exposure wearing only a standard hat. The old wind response and
        // sweat ceiling pushed walking over the danger threshold even in a light breeze.
        var hat = new EnvironmentSample { AirTemperatureC = 50, RadiantTemperatureC = 50,
            AbsorbedSolarPowerW = config.SolarPowerWAtFullExposure * (1 - config.HeadgearDefaultShadeFraction),
            ClothingInsulationClo = .1, ClothingEvaporativeResistanceM2PaPerW = 2.5,
            RelativeHumidity = HumidityModel.RelativeHumidity(.5, 0, 20, 50) };
        var walking = Exertion.MovementPowerW(ExertionKind.Walking);
        var calm = Simulate(initial, hat, walking);
        foreach (var speed in new[] { .1, .5, 1d })
        {
            var breeze = Simulate(initial, hat with { WindSpeedMps = speed }, walking);
            if (breeze.HeatStress || breeze.Peak > calm.Peak + .5 || initial.BodyWaterL - breeze.Body.BodyWaterL > 4)
                throw new Exception($"Excessive hot-wind load at {speed} m/s: {breeze.Peak:F2} C.");
        }
        var humidHat = hat with { RelativeHumidity = .30 };
        var resting = Simulate(initial, humidHat, 0);
        var active = Simulate(initial, humidHat, walking);
        if (resting.HeatStress || active.HeatStress || resting.Peak >= active.Peak || active.Peak <= calm.Peak)
            throw new Exception("Humidity or movement reversed the resting and walking heat loads.");
        var muggy = Simulate(initial, hat with { RelativeHumidity = .40 }, walking, 2);
        var thirsty = Simulate(initial with { BodyWaterL = profile.ReferenceBodyWaterL - 7.3 },
            hat with { WindSpeedMps = 1 }, walking, 1);
        if (!muggy.HeatStress || !thirsty.HeatStress)
            throw new Exception("Severe humidity or dehydration lost its heat risk.");
        Console.WriteLine($"50 C with hat: dry walking {calm.Peak:F2} C, 30% RH standing {resting.Peak:F2} C, walking {active.Peak:F2} C.");

        var hotDayHumidity = HumidityModel.RelativeHumidity(.5, 0, 20, 54.3);
        var hotDryDay = Simulate(initial, sunny with { AirTemperatureC = 54.3, RadiantTemperatureC = 54.3,
            RelativeHumidity = hotDayHumidity, ClothingInsulationClo = .6,
            ClothingEvaporativeResistanceM2PaPerW = 15 }, 0);
        if (hotDayHumidity >= .15 || hotDryDay.Peak >= 39 || hotDryDay.HeatStress)
            throw new Exception($"Hot-season humidity estimate caused excessive resting heat: RH {hotDayHumidity:P0}, peak {hotDryDay.Peak:F2} C.");
        Console.WriteLine($"Hot-season estimate at 54.3 C: RH {hotDayHumidity:P0}, four-hour resting peak {hotDryDay.Peak:F2} C.");
        var hotShade = Simulate(initial, sunny with { AirTemperatureC = 50, RadiantTemperatureC = 50,
            RelativeHumidity = HumidityModel.RelativeHumidity(.5, 0, 20, 50), AbsorbedSolarPowerW = 0,
            ClothingInsulationClo = 0, ClothingEvaporativeResistanceM2PaPerW = 1 }, 0);
        var undergroundAir = MicroclimateTemperatureModel.UndergroundAir(20, 50, 3);
        var underground = Simulate(initial, sunny with { AirTemperatureC = undergroundAir, RadiantTemperatureC = undergroundAir,
            RelativeHumidity = HumidityModel.RelativeHumidity(.5, 0, 20, undergroundAir), AbsorbedSolarPowerW = 0,
            ClothingInsulationClo = 0, ClothingEvaporativeResistanceM2PaPerW = 1 }, 0);
        if (hotShade.Peak >= 40 || undergroundAir >= 35 || underground.Peak >= 38)
            throw new Exception($"Shaded or underground hot-weather temperatures exceeded bounds: surface {hotShade.Peak:F2} C, underground air {undergroundAir:F1} C, core {underground.Peak:F2} C.");
        Console.WriteLine($"At 50 C outdoors, four-hour shaded peak {hotShade.Peak:F2} C; 3 blocks underground air {undergroundAir:F1} C, core peak {underground.Peak:F2} C.");
        var openRadiant = MicroclimateTemperatureModel.Radiant(50, 20, 1, false);
        var shodRadiant = MicroclimateTemperatureModel.Radiant(50, 20, 1, true);
        var shadedRadiant = MicroclimateTemperatureModel.Radiant(50, 20, 0, false);
        var shadedAndShodRadiant = MicroclimateTemperatureModel.Radiant(50, 20, 0, true);
        if (!(shodRadiant < openRadiant && shadedRadiant <= openRadiant - 10
            && shadedAndShodRadiant < shadedRadiant))
            throw new Exception("Shade and footwear did not lower modeled radiant temperature.");
    }

    internal static void Honey()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "../../../../../");
        using var foods = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root, "assets/vsslssmod/config/foods.json")));
        var honey = foods.RootElement.GetProperty("Foods").EnumerateArray().Single(f =>
            f.GetProperty("Codes").EnumerateArray().Any(code => code.GetString() == "game:honeyportion"));
        var profile = BodyProfile.Default;
        var kernel = new SimulationKernel(profile);
        var environment = new EnvironmentSample { AirTemperatureC = 27, RadiantTemperatureC = 27,
            RelativeHumidity = .65, ClothingInsulationClo = 0, ClothingEvaporativeResistanceM2PaPerW = 1,
            AbsorbedSolarPowerW = new SeraphServerConfig().SolarPowerWAtFullExposure };

        foreach (var fullGlycogen in new[] { false, true })
        foreach (var litres in new[] { 0d, .1, .5 })
        {
            var mass = litres * 1000 * honey.GetProperty("Density").GetDouble();
            var water = mass / 100 * honey.GetProperty("WaterGPer100G").GetDouble();
            var nutrition = NutritionState.Starting() with { GutMassG = mass, GutFoodWaterG = water };
            foreach (var nutrient in honey.GetProperty("Per100G").EnumerateObject())
                nutrition.Pending[Nutrients.IndexOf(nutrient.Name)] = mass / 100 * nutrient.Value.GetDouble();
            var body = BodyState.Create(profile) with { GutWaterL = water / 1000,
                GutEnergyKJ = mass / 100 * honey.GetProperty("EnergyKJPer100G").GetDouble(),
                GlycogenEnergyKJ = fullGlycogen ? profile.GlycogenCapacityKJ : profile.InitialGlycogenEnergyKJ };
            var peak = body.CoreTemperatureC;
            for (var t = 0; t < 4 * 3600; t += 8)
            {
                var step = kernel.Advance(body, environment, new() { Nutrition = nutrition }, 8);
                if (!step.Accepted) throw new Exception(step.Error);
                var materials = DietaryMetabolism.FinishMaterials(step.Nutrition!, step.State, profile,
                    8, 0, 1, 1, step.Diagnostics.ConversionHeatJ / 1000);
                body = materials.Body;
                nutrition = materials.Nutrition;
                peak = Math.Max(peak, body.CoreTemperatureC);
                var d = step.Diagnostics;
                var mealHeatJ = d.ConversionHeatJ + (body.CoreTemperatureC - step.State.CoreTemperatureC) * profile.CoreHeatCapacityJPerK;
                if (mealHeatJ > 25 * 8 + 1e-7 || Math.Abs(d.FuelBalanceResidualKJ) > 1e-7
                    || Math.Abs(d.HeatBalanceResidualJ) > 1e-6
                    || Math.Abs(new ThermalLedger().Add(d).HeatInJ - d.MetabolicEnergyJ + d.ExternalWorkJ - d.ConversionHeatJ) > 1e-7)
                    throw new Exception("Meal heat exceeded its shared rate or broke the settlement ledger.");
            }
            Console.WriteLine($"Honey {litres:F1} L, full glycogen {fullGlycogen}: peak {peak:F2} C.");
            if (peak >= 38) throw new Exception("Honey overheated a resting, unclothed player at 27 C.");
        }
    }
}
