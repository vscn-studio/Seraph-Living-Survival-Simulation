"""Explicit Seraph cooking model, applied to nutrient amounts, never to concentrations alone.

These conservative coefficients are simulation parameters where a matched cooked
food record is unavailable, not laboratory measurements or USDA retention data.
Minerals remain in the food/broth; heat reduces vitamins. Drying separately removes
water and increases concentration without creating nutrients. Keep in sync with
FoodMicronutrients.CookingRetention, exercised by the release intake tests.
"""
RETENTION = {"calciumMg": 1, "ironMg": 1, "zincMg": 1, "vitaminAUgRAE": .8, "vitaminCMg": .5,
             "b1Mg": .7, "b6Mg": .8, "folateUgDFE": .7, "b12Ug": .8}


def cook_portion(profile, water_loss, stage='cooked'):
    """Derive a single serving from its raw clone. Water loss is a fraction of input water."""
    water = profile['WaterGPer100G']
    yield_ratio = 1 - water * water_loss / 100
    exposure = {'partbaked': .5, 'charred': 2}.get(stage, 1)
    # Discard the scorched part of an overbaked serving after evaporation.
    edible = .85 if stage == 'charred' else 1
    profile['PortionG'] *= yield_ratio * edible
    profile['WaterGPer100G'] = water * (1 - water_loss) / yield_ratio
    for key in ('SodiumMgPer100G', 'PotassiumMgPer100G'):
        profile[key] /= yield_ratio
    for key in profile['Per100G']:
        profile['Per100G'][key] /= yield_ratio
    for key in profile['MicroPer100G']:
        profile['MicroPer100G'][key] *= RETENTION[key] ** exposure / yield_ratio
    profile.pop('CookedReference', None)
    profile.pop('CookedQuantityScale', None)
    profile['Preparation'] = stage
    profile['PortionBasis'] += (f'; Seraph yield: evaporate {water_loss:.0%} of water, '
                                f'{exposure:g} heat stage(s), {edible:.0%} edible')
    return profile
