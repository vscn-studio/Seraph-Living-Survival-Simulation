"""Reviewed food identities for the installed 1.22.7 pack.

Use named food records, actual recipe counts, or explicit species/composition
models. No native food-category substitution is used here. Serving weights for
unweighed items are declared game portions, not purported laboratory measures.
"""
import copy
from food_processing import RETENTION, cook_portion


def extend_pack(foods, add, clone, find, dehydrate, composite, data):
    def remove(code):
        for p in foods[:]:
            if code in p['Codes']:
                p['Codes'].remove(code)
                if not p['Codes']: foods.remove(p)

    def record(ndb, codes, mass, basis, prep='raw', density=1):
        for code in codes: remove(code)
        return add(ndb, codes, mass, basis, prep, 'substitution', density)

    def alias(code, parent, scale=1, prep=None, basis=None):
        remove(code)
        return clone(code, parent, scale, basis or 'Same edible ingredient and declared portion as '+parent, prep)

    def mix(code, parts, basis, prep='prepared', output=1):
        remove(code)
        p=composite([code], parts, basis, prep)
        p['PortionG']=sum(f['PortionG']*q for f,q in parts)/output
        p['PortionMethod']='explicit'
        return p

    def heated(code, parent, prep='cooked'):
        p=alias(code,parent,prep=prep)
        p.pop('CookedReference',None)
        p['MicroPer100G']={k:v*RETENTION[k] for k,v in p['MicroPer100G'].items()}
        p['PortionBasis']+='; one heating stage, Seraph retention model'
        return p

    def liquid(ndb, codes, density=1, prep='as-served'):
        return record(ndb,codes,100*density,
            f'Actual consumed volume; density {density:g} g/mL; named liquid composition substitution',prep,density)

    def dilute(code, parent, fraction, density=1):
        p=alias(code,parent,prep='liquid')
        p.pop('CookedReference',None)
        p['Density']=density;p['PortionG']=100*density
        p['WaterGPer100G']=100-(100-p['WaterGPer100G'])*fraction
        for section in ['Per100G','MicroPer100G']:
            p[section]={k:v*fraction for k,v in p[section].items()}
        p['SodiumMgPer100G']*=fraction;p['PotassiumMgPer100G']*=fraction
        p['EnergyKJPer100G']*=fraction
        p['AlcoholGPer100G']=p.get('AlcoholGPer100G',0)*fraction
        p['PortionBasis']=f'Actual volume at {density:g} g/mL; {fraction:g} mass fraction of {parent}, balance water; explicit dilution model'
        return p

    mix('reference:rustic-roux-flour',[(find('game:flour-'+grain),1/6) for grain in
        ['spelt','rye','flax','rice','amaranth','sunflower']],
        'Rustic Cookery one flour per dish; average whole-grain flour for earlier bowls without retained ingredient identity; six default servings','milled')

    record('11026',['game:vegetable-bambooshoot'],120,'USDA bamboo shoots; declared 120 g shoot serving')
    cook_portion(alias('reference:cooked-bambooshoot','game:vegetable-bambooshoot'),.10)
    find('game:vegetable-bambooshoot')['CookedReference']='reference:cooked-bambooshoot'
    raw_root=record('11254',['game:cattailroot','game:papyrusroot'],100,'Raw lotus rhizome composition analogue; 100 g edible wetland root')
    raw_root['CookedReference']='game:vegetable-cookedcattailroot'
    root=cook_portion(alias('game:vegetable-cookedcattailroot','game:cattailroot'),.15)
    root['Codes'].append('game:vegetable-cookedpapyrusroot')
    record('12155',['game:treeseed-walnut'],4,'USDA walnut kernels; one edible nut, two halves, 4 g')
    alias('cottageindustry:motleyapple','game:fruit-redapple')
    # The animal species are absent from SR Legacy. A named invertebrate analogue
    # is explicit rather than treating these foods as eggs via the Protein category.
    record('15149',['game:insect-grub','game:insect-termite','game:insect-termite-stick'],10,
           'Raw shrimp invertebrate composition analogue; 10 g edible insect serving, stick excluded')
    record('15149',['primitivesurvival:nightcrawler'],3,
           'Raw shrimp invertebrate composition analogue; 3 g edible worm serving')
    alias('game:pickledlegume-soybean','game:legume-soybean',prep='pickled')
    def curing_salt(p, raw_mass):
        # Retained salt is modeled at 2% of the original meat mass, not 2% sodium.
        # Concentrate that same salt allowance after smoking; retain native K/Na.
        p['SodiumMgPer100G']+=raw_mass*.02*1000*.393*100/p['PortionG']
        p['Per100G'].pop('electrolytes',None)
        p.pop('CookedReference',None)
        p['PortionBasis']+='; retained salt model: 2 g NaCl per 100 g original meat, 39.3% sodium'
        return p

    for kind in ['redmeat','bushmeat','poultry','fish']:
        raw_mass=find('game:'+kind+'-raw')['PortionG']
        p=alias('game:'+kind+'-cured','game:'+kind+'-raw',prep='cured')
        curing_salt(p,raw_mass)
        # Meals must use a salted cooked reference, not unsalted meat or raw vitamins.
        cooked=alias('reference:cooked-cured-'+kind,'game:'+kind+'-cooked',prep='cooked')
        curing_salt(cooked,raw_mass)
        p['CookedReference']=cooked['Codes'][0]
        if kind!='poultry':
            for code in ['game:'+kind+'-cured-smoked','butchering:smoked-cured-'+kind]:
                curing_salt(find(code),raw_mass)
            curing_salt(find('primitivesurvival:jerky-'+kind+'-cured'),raw_mass/4)
        for family in ['smokedmeat','curedsmokedmeat']:
            for state in ['raw','partbaked','cooked','charred']:
                parent='game:'+kind+'-smoked' if kind!='poultry' else 'game:poultry-cooked'
                p=alias(f'primitivesurvival:{family}-{kind}-{state}',parent,prep='smoked')
                if family=='curedsmokedmeat':curing_salt(p,raw_mass)
    for family in ['fishfillet','crabmeat']:
        for state in ['partbaked','charred']:
            alias(f'primitivesurvival:{family}-{state}',f'primitivesurvival:{family}-cooked',prep=state)

    # Prime-cut variants consume one full meat unit; smoking removes water only.
    alias('butchering:primemeat-*','butchering:primemeat-cooked',prep='cooked')
    alias('butchering:primemeat-healing','butchering:primemeat-cooked',prep='cooked')
    curing_salt(alias('butchering:primemeat-curedhealing','butchering:primemeat-healing',prep='cured'),
                find('butchering:primemeat-raw')['PortionG'])
    for code in ['butchering:smoked-none-primemeat','butchering:smoked-healing-primemeat']:
        remove(code)
        dehydrate(code,'butchering:primemeat-cooked',data['19002']['255'],'19002',
                  'One prime meat per smoked prime meat; cooked edible dry matter conserved')
        if code=='butchering:smoked-healing-primemeat':
            curing_salt(find(code),find('butchering:primemeat-raw')['PortionG'])

    # Whole cassava -> soaked -> dried -> flour is a material chain, not raw
    # cassava nutritional density assigned to a dry loaf.
    alias('game:rawcassava-raw','game:vegetable-cassava')
    soaked=heated('game:rawcassava-soaked','game:vegetable-cassava',prep='soaked')
    dehydrate('game:rawcassava-dried',soaked['Codes'][0],12,'20068',
              'Cassava drying; 12 percent final moisture model; one root per output')
    alias('game:flour-cassava','game:rawcassava-dried',prep='milled')
    # Water is an ingredient with known zero nutrient content, not a missing record.
    water=copy.deepcopy(find('game:milkportion'))
    water.update(PortionG=1000, WaterGPer100G=100, EnergyKJPer100G=0, SodiumMgPer100G=0, PotassiumMgPer100G=0)
    for section in ['Per100G','MicroPer100G']:water[section]={k:0 for k in water[section]}
    mix('game:dough-cassava',[(find('game:flour-cassava'),1),(water,1)],
        'Game dough: one cassava flour plus 1 L water','dough')
    remove('game:bread-cassava-perfect')
    dehydrate('game:bread-cassava-perfect','game:dough-cassava',data['18077']['255'],'18077',
              'One cassava dough per loaf; bread moisture reference')
    for grain in ['spelt','rye','flax','rice','cassava','amaranth','sunflower','millet']:
        for state in ['partbaked','charred']:
            p=alias(f'game:bread-{grain}-{state}',f'game:bread-{grain}-perfect',prep=state)
            if state=='charred':p['MicroPer100G']={k:v*RETENTION[k] for k,v in p['MicroPer100G'].items()}

    beet=record('11080',['pemmican:vegetable-sugarbeet-raw'],136,'Sugar beet root model: beet micronutrients, 18 percent available carbohydrate')
    beet['Per100G']['carbohydrate']=18;beet['WaterGPer100G']=77
    for veg in ['potato','corn']:
        parent=f'pemmican:vegetable-{veg}-raw'
        alias(f'pemmican:choppedvegetable-pickled{veg}',parent,prep='pickled')
        alias(f'pemmican:pickledvegetable-pickled{veg}',parent,prep='pickled')
        for state,loss in [('partbaked',.08),('perfect',.20),('charred',.40)]:
            code=f'pemmican:cookedchoppedvegetable-{veg}-{state}'
            cooked=find(code) if state=='perfect' else cook_portion(alias(code,parent),loss,state)
            cooked['Codes'].extend([f'pemmican:{family}-{veg}-{state}' for family in ['cookedvegetable','roastvegetable']])
            if state!='perfect': cooked['Codes'].append(f'pemmican:vegetable-{veg}-{state}')
            if veg=='potato':
                cooked['Codes'].extend([f'pemmican:{family}-pickledpotato-{state}' for family in ['cookedvegetable','cookedchoppedvegetable']])
    # Mill a chopped ear, not 102 g of dry grain. Milling changes moisture,
    # not the kernel's vitamin budget. The oven applies the first heat stage.
    corn=find('pemmican:choppedvegetable-corn')
    flour=alias('pemmican:flour-corn','pemmican:choppedvegetable-corn',prep='milled')
    flour.pop('CookedReference',None)
    moisture=data['20019']['255']
    ratio=(100-moisture)/(100-corn['WaterGPer100G'])
    flour['PortionG']/=ratio
    flour['WaterGPer100G']=moisture
    for section in ['Per100G','MicroPer100G']:
        flour[section]={k:v*ratio for k,v in flour[section].items()}
    for key in ['SodiumMgPer100G','PotassiumMgPer100G']: flour[key]*=ratio
    flour['PortionBasis']='One chopped corn serving milled to NDB 20019 flour moisture, dry matter retained'
    # One potato plus a 20 mL oil charge (or a rendered fat item). The
    # common fried output retains 16 g fat. Discard excess frying medium.
    oil=find('pemmican:foodoilportion-corn')
    batch=mix('reference:chips-input',[(find('pemmican:choppedvegetable-potato'),1),(oil,16/oil['PortionG'])],
              'One potato plus 16 g absorbed frying fat, common oil/tallow output')
    chips=dehydrate('pemmican:chips-potato','reference:chips-input',data['19411']['255'],'19411',
                    'Fried potato, 16 g absorbed fat, 0.6 g retained salt, final chip moisture')
    chips['SodiumMgPer100G']+=.6*393*100/chips['PortionG']
    alias('pemmican:chips-pack','pemmican:chips-potato',5,basis='Five chip portions per wrapped pack')
    foods.remove(batch)
    for grain in ['corn','potato']:
        parts=[(flour,1),(water,1)]
        basis='One corn flour portion + 1 L water'
        if grain=='potato':
            # The pack recipe adds potato to flour; it does not mill potato into
            # the whole loaf. Its output loses the selected flour identity.
            grains=['spelt','rye','flax','rice','amaranth','sunflower']
            parts=[(find('game:flour-'+g),1/len(grains)) for g in grains]+[(find('pemmican:choppedvegetable-potato'),1),(water,1)]
            basis='One averaged whole-grain flour + one chopped potato + 1 L water; output does not retain flour identity'
        mix(f'pemmican:dough-{grain}',parts,basis,'dough')
        remove(f'pemmican:bread-{grain}-perfect')
        dehydrate(f'pemmican:bread-{grain}-perfect',f'pemmican:dough-{grain}',data['18077']['255'],'18077',
                  'One dough per loaf; bread moisture reference')
        for state in ['partbaked','charred']:
            alias(f'pemmican:bread-{grain}-{state}',f'pemmican:bread-{grain}-perfect',prep=state)
    for grain,domain in [('cassava','game'),('corn','pemmican'),('potato','pemmican')]:
        bread=f'{domain}:bread-{grain}-perfect'
        alias(f'pemmican:rusks-{grain}-raw',bread)
        dehydrate(f'pemmican:rusks-{grain}-dry',bread,data['18224']['255'],'18224','One loaf per dried rusk')
    # One 140 g potato grind cannot produce 100 g starch: recover 80% of its carbohydrate.
    starch_mass=140*find('pemmican:vegetable-potato-raw')['Per100G']['carbohydrate']/data['20027']['205']*.8
    record('20027',['pemmican:starch-dry'],starch_mass,'Starch extraction: 80 percent of carbohydrate in 140 g potato grind','dried')
    starch=alias('pemmican:starch-raw','pemmican:starch-dry')
    starch['PortionG']=starch_mass*2;starch['WaterGPer100G']=50+starch['WaterGPer100G']/2
    for section in ['Per100G','MicroPer100G']:starch[section]={k:v/2 for k,v in starch[section].items()}
    starch['PortionBasis']='Wet starch: extracted starch plus equal retained water'
    dilute('pemmican:starchwaterportion','pemmican:starch-dry',starch_mass/5000)

    # Both barrel recipes retain the entire milk volume. Fermentation consumes
    # part of the lactose. No curd concentration occurs before whey removal.
    curds=alias('game:curdledmilkportion','game:milkportion',prep='fermented',
                basis='Game 20 or 25 L milk yields the same volume of curdled milk; 15% lactose fermented')
    curds['Per100G']['carbohydrate']*=.85
    cottage=alias('game:cottagecheeseportion','game:curdledmilkportion',prep='salted',
                  basis='Game 5 L curdled milk plus one 20 g salt item yields 5 L soft curds with whey')
    cottage['SodiumMgPer100G']+=20*393/51.5
    liquid('19296',['game:honeyportion'],1.42)
    record('19296',['game:honeycomb'],284,'Game 1.22.8 squeezing or pressing: 0.2 L honey at 1.42 g/mL, wax excluded','as-served')
    liquid('19297',['game:jamhoneyportion'],1.3)
    liquid('02048',['game:vinegarportion'],1.01)
    liquid('14037',['game:spiritportion-*','game:alcoholportion','pemmican:alcohol-*'],.95,'distilled')
    liquid('14106',['game:ciderportion-*'],.99,'fermented')
    # Grain beers are not fruit wine. Exact grain codes take precedence.
    liquid('14003',['game:ciderportion-'+g for g in ['spelt','rye','amaranth','cassava']]+['pemmican:beer-*'],1.01,'fermented')
    liquid('43479',['game:ciderportion-rice'],.99,'fermented')
    # Herbal Infusions 1.48.2 stores herb and quality, but does not retain the
    # original fruit/grain. Use the corresponding beverage base. Buff strength
    # and native intoxication are not composition measurements.
    tea=liquid('14381',['herbalinfusions:teaportion-*'],1,'brewed')
    liquid('14106',[f'herbalinfusions:infused{grade}ciderportion-*' for grade in ('','strong','potent')]
           +['herbalinfusions:blendportion'],.99,'fermented')
    liquid('14037',[f'herbalinfusions:infused{grade}spiritportion-*' for grade in ('','strong','potent')]
           +['herbalinfusions:essenceportion-*'],.95,'distilled')
    # Both mash runs produce the same wort. Split the two flour portions
    # between the first and second litre. Keep the filtered fibre in the mash.
    flour=mix('reference:wort-flour',[(find('game:flour-'+g),1/6) for g in
              ('spelt','rye','flax','rice','amaranth','sunflower')],'Mean flour for an unidentified mash')
    wort=dilute('herbalinfusions:wortportion',flour['Codes'][0],flour['PortionG']/1000)
    foods.remove(flour)
    wort['WaterGPer100G']+=wort['Per100G']['fiber']
    wort['Per100G']['fiber']=0
    wort['PortionBasis']='Herbal Infusions first and second wort share two 50 g flour portions over 2 L, mean of six grains, fibre filtered out'
    must=dilute('herbalinfusions:mustportion','game:honeycomb',find('game:honeycomb')['PortionG']/5000)
    must['PortionBasis']='Herbal Infusions mash-must, one edible honeycomb in 5 L'
    # Reference fermentation at fixed game volume. Debit the sugar used for
    # ethanol and vented CO2. Count ethanol separately from food energy.
    for kind,base in [('herbalale',wort),('herbalmead',must),('teawine',must)]:
        drink=alias(f'herbalinfusions:{kind}portion-*',base['Codes'][0],prep='fermented')
        if kind=='teawine':
            # Tea replaces water in the same 5 L honey recipe.
            for field in ('Per100G','MicroPer100G'):
                for key,value in tea[field].items():drink[field][key]+=value
            for key in ('SodiumMgPer100G','PotassiumMgPer100G'):drink[key]+=tea[key]
            drink['WaterGPer100G']-=100-tea['WaterGPer100G']
        used=drink['Per100G']['carbohydrate']*.8
        drink['Per100G']['carbohydrate']-=used
        drink['AlcoholGPer100G']=used*.5
        drink['WaterGPer100G']+=used*.5
        drink['PortionBasis']=base['PortionBasis']+(' of tea' if kind=='teawine' else '')+', 80% carbohydrate fermented, 0.5 g ethanol per gram used'
    salted_milk=alias('pemmican:saltmilkportion','game:milkportion',prep='salted')
    # Half a gram of table salt per 100 g serving; retain physical sodium.
    salted_milk['SodiumMgPer100G']+=196.5
    salted_milk['Per100G'].pop('electrolytes',None)
    for kind,ndb in [('green','11666'),('salt','11445'),('brown','11445'),('red','11446')]:
        record(ndb,['pemmican:algae-grind-'+kind],30,'Named wet seaweed composition; 30 g drained serving','ground')

    # Syrup and juice concentrations are explicit, independent of satiety. The
    # pack boils 1 L beet juice to .2 L syrup and 1 L cane juice to .4 L syrup.
    liquid('90480',['pemmican:syrup-cane'],1.35,'syrup')
    liquid('19335',['reference:sucrose'],1)
    # Refining excludes trace residues; sugar -> syrup is exactly one 100 g item per litre.
    for code in ['pemmican:sugar','reference:sucrose']:
        sugar=find(code);sugar['MicroPer100G']={k:0 for k in sugar['MicroPer100G']}
        sugar['Per100G']={'carbohydrate':100,'protein':0,'fat':0,'fiber':0}
        sugar['WaterGPer100G']=0
    dilute('pemmican:syrup-sugar','reference:sucrose',100/1040,1.04)
    dilute('pemmican:syrup-beet','reference:sucrose',.65,1.32)
    dilute('pemmican:sugarjuice-cane','pemmican:syrup-cane',.2*1.35/1.08,1.08)
    dilute('pemmican:sugarjuice-beet','pemmican:syrup-beet',.2*1.32/1.05,1.05)
    dilute('pemmican:sugarjuice-potato','pemmican:starch-dry',starch_mass/(125*1.05),1.05)
    for plant,parent in [('sugarcane','pemmican:sugarjuice-cane'),('sugarbeet','pemmican:vegetable-sugarbeet-raw'),('potato','pemmican:vegetable-potato-raw')]:
        p=alias('pemmican:sugargrind-'+plant,parent,prep='ground')
        p['PortionG']=136 if plant=='sugarbeet' else 140;p['PortionBasis']='Ground plant serving 140 g; covers .125 L press yield plus retained solids; named plant/juice analogue'
    for kind in ['beet','cane','sugar','potato','corn']:
        parent='pemmican:syrup-'+kind if kind in ['beet','cane','sugar'] else 'pemmican:starch-dry'
        dilute('pemmican:wort-'+kind,parent,.15,1.04)
    # Fantasy medicinal plants use named botanical analogues. No fortified aloe
    # drink or pharmaceutical healing value is interpreted as vitamin C content.
    record('11206',['pemmican:aloe'],50,'Raw cucumber peeled; watery edible gel analogue, declared 50 g portion')
    alias('pemmican:healbulb','game:vegetable-onion')
    juices=[]
    for plant in ['aloe','healbulb']:
        parent='pemmican:'+plant
        juice=dilute('pemmican:medjuice-'+plant,parent,.8*find(parent)['PortionG']/250)
        juice['WaterGPer100G']+=juice['Per100G']['fiber']
        juice['Per100G']['fiber']=0
        juice['PortionBasis']=f'One {plant} yields 250 mL by pressing or cooking; 80% soluble retention, fibre excluded'
        juices.append(juice)
    # Both inputs make the same concentrate. Bound every nutrient by the
    # poorer input so the shared output never upgrades aloe to onion solids.
    refined=alias('pemmican:medrefined-healbulb',juices[0]['Codes'][0],prep='cooked',
                  basis='1 L aloe or healbulb juice to 0.5 L concentrate; lower shared nutrient amounts, one heat stage')
    for section in ['Per100G','MicroPer100G']:
        refined[section]={k:2*min(j[section][k] for j in juices)*RETENTION.get(k,1) for k in refined[section]}
    for key in ['SodiumMgPer100G','PotassiumMgPer100G']: refined[key]=2*min(j[key] for j in juices)
    refined['WaterGPer100G']=100-2*min(100-j['WaterGPer100G'] for j in juices)
    liquid('14106',['pemmican:medbrew-raw','pemmican:medbrew-fine'],.99,'fermented')

    # Blood is an explicit whole-blood model, not milk or fatty blood sausage.
    # 150 g/L hemoglobin * 3.47 mg Fe/g Hb gives 520.5 mg Fe/L. Protein
    # includes plasma proteins; remaining micros use declared trace assumptions.
    blood=copy.deepcopy(find('game:milkportion'))
    blood.update(Codes=['butchering:bloodportion'],Source='Seraph whole-blood composition model; hemoglobin iron stoichiometry',
        Coverage='substitution',Preparation='raw',PortionG=105,Density=1.05,WaterGPer100G=80,
        PortionBasis='1.05 g/mL; Hb 150 g/L, Fe 3.47 mg/g Hb; protein 19 g/100 g; explicit trace nutrient model',
        # Whole-blood trace electrolytes model: 320 mg sodium and 200 mg
        # potassium per 100 g; values remain physical composition inputs.
        SodiumMgPer100G=320,PotassiumMgPer100G=200,
        Per100G={'carbohydrate':.1,'protein':19,'fat':.2,'fiber':0},
        MicroPer100G={'calciumMg':6,'ironMg':49.57,'zincMg':.2,'vitaminAUgRAE':10,'vitaminCMg':1,
                     'b1Mg':.02,'b6Mg':.05,'folateUgDFE':10,'b12Ug':.5})
    # Keep Hb-derived mg intact, but calibrate its game reserve yield to 6%.
    # 0.2 L blood then supplies 11.45 points (about half a day's 22 points).
    # This is a gameplay coefficient, not a physiological absorption claim.
    blood['MicroReserveScale']={'ironMg':.06}
    foods.append(blood)
    # Butchering 1.14.3 has one undifferentiated offal drop. Cleaning is 1:1.
    # Only the mixed offal is a game ingredient. Keep both USDA inputs local.
    liver=record('13325',['reference:beef-liver'],25,'Liver component of mixed offal')
    tripe=record('13341',['reference:beef-tripe'],25,'Tripe component of mixed offal')
    composite(['butchering:offal-clean','butchering:offal-bloody'],[(liver,1),(tripe,1)],
              'Butchering mixed offal, 25 g liver (NDB 13325) and 25 g tripe (NDB 13341). Cleaning preserves edible mass',
              'raw','substitution')
    foods.remove(liver)
    foods.remove(tripe)
    for kind,parts in [
        ('bloodsausage',[(blood,2),(find('game:redmeat-raw'),2),(find('butchering:offal-clean'),1)]),
        ('blackpudding',[(blood,8),(find('game:fat-rendered'),1),(find('butchering:offal-clean'),1)])]:
        raw=f'butchering:sausage-{kind}-raw'
        mix(raw,parts,'Butchering blood sausage recipe; blood, meat/fat and mixed offal; redmeat variant for shared sausage output','raw')
        cooked=f'butchering:sausage-{kind}-cooked'
        dehydrate(cooked,raw,data['07005']['255'],'07005','One raw sausage per cooked sausage; measured blood sausage moisture analogue')
        find(raw)['CookedReference']=cooked
        dehydrate(f'butchering:sausage-{kind}-smoked',cooked,35,'19002','One cooked sausage per smoked sausage; declared 35 percent final moisture model')
    for grain in ['spelt','rye','flax','rice','cassava','amaranth','sunflower']:
        dough=f'butchering:blooddough-{grain}'
        mix(dough,[(find('game:flour-'+grain),1),(blood,2)],'Butchering: one flour + .2 L blood','dough')
        perfect=f'butchering:bloodbread-{grain}-perfect'
        remove(perfect)
        dehydrate(perfect,dough,data['18077']['255'],'18077','One blood dough per loaf; blood iron and flour retained')
        for state in ['partbaked','charred']:alias(f'butchering:bloodbread-{grain}-{state}',perfect,prep=state)
    # Include static candidates which have no native direct-eating nutrition.
    for code,parent in [('pemmican:kebab-raw','pemmican:kebab-cooked'),('pemmican:kebab-mushroom-raw','pemmican:kebab-mushroom')]:
        alias(code,parent,prep='raw')
    for state,parent in [('raw','pemmican:pemmican-raw'),('dried','pemmican:pemmican-bar')]:
        for salt in ['basic','salted']:alias(f'game:pemmican-{state}-{salt}',parent,prep=state)

    remove('pemmican:longmilk-dry')
    milk_litre=alias('reference:milk-litre','game:milkportion',100)
    dehydrate('pemmican:longmilk-dry','reference:milk-litre',data['01212']['255'],'01212',
              'One litre milk per powder; input milk dry matter and minerals conserved')
    # Pressing yields 70 percent of edible mass, excluding fibre. The remaining
    # pulp is not counted as an additional human food in this pack.
    for p in list(foods):
        if not p['Codes'][0].startswith('game:juiceportion-'): continue
        fruit=p['Codes'][0].split('juiceportion-')[1]
        parent=find('game:fruit-'+('redapple' if fruit=='apple' else fruit))
        p['Density']=1;p['PortionG']=10
        p['Per100G']=dict(parent['Per100G']);p['Per100G']['fiber']=0
        p['MicroPer100G']=dict(parent['MicroPer100G'])
        for key in ['SodiumMgPer100G','PotassiumMgPer100G']:p[key]=parent[key]
        p['WaterGPer100G']=parent['WaterGPer100G']+parent['Per100G']['fiber']
        p['Source']=parent['Source'];p['Coverage']='recipe'
        p['PortionBasis']='Press: 0.7 mL per gram input edible fruit, fibre left in pulp; remaining nutrients at parent concentration'

    # Remaining named families use explicit edible portions. Native satiety must
    # not inflate a lean fish chunk into a kilogram or alter a recipe in a meal.
    portions={
        'butchering:primemeat-*':250*77/113, 'game:fishchunk-*':180,
        'butchering:smoked-none-primemeat':50,'butchering:smoked-healing-primemeat':50,
        'butchering:sausage-bloodsausage-*':150,
    }
    for p in foods:
        if p['PortionG']>0:continue
        code=p['Codes'][0]
        mass=portions.get(code)
        if mass is None and code.startswith('primitivesurvival:smokedmeat-'):
            kind=code.split('-')[1]
            mass=find('game:'+kind+('-smoked' if kind!='poultry' else '-cooked'))['PortionG']
        if mass is None:raise ValueError('Missing explicit portion: '+code)
        p['PortionG']=mass;p['PortionMethod']='explicit'
        p['PortionBasis']=f'Named food composition; declared edible serving {mass:g} g; invariant under native satiety and meal category'
    for shape in ['standard','long']:
        for size in [2,4,7,9]:
            alias(f'game:fishchunk-{shape}-{size}-cooked','game:fish-cooked',size/4,
                  basis=f'Cooked cod fillet 180 g at size 4; game fish chunk size {size}/4, same edible density')

    add_oil_profiles(foods)
    add_cracklings(foods)
    add_fish_bone(foods)

    # B-complex must not disappear when any one of its four components is absent.
    # Every ingredient now has all fields, and composites retain all nine.
    for p in foods:
        macro=p['Per100G']
        p['EnergyKJPer100G']=macro.get('carbohydrate',0)*17+macro.get('protein',0)*17+macro.get('fat',0)*37


def add_oil_profiles(foods):
    olive = next(p for p in foods if 'expandedfoods:foodoilportion-olive' in p['Codes'])
    olive['Codes'].append('game:oilportion-olive')
    seeds = copy.deepcopy(next(p for p in foods if 'pemmican:foodoilportion-corn' in p['Codes']))
    seeds['Codes'] = ['game:oilportion-' + crop for crop in ('flax', 'sunflower', 'peanut', 'soybean')]
    seeds['Coverage'] = 'substitution'
    seeds['PortionG'] = 9.1
    seeds['PortionBasis'] = 'Seed oil using corn oil composition. 100 units/L at 0.91 g/mL, split by actual volume in the dish.'
    foods.append(seeds)


def add_cracklings(foods):
    def profile(code):
        return next(p for p in foods if code in p['Codes'])

    meat = profile('game:redmeat-cooked')
    lump = profile('game:fat-rendered')
    lump_fat = lump['PortionG'] * lump['Per100G']['fat'] / 100
    # The pot accepts two cuts and the straining recipe combines two batches.
    # Limit separation to whole lumps within 80% of available fat. All cuts
    # share the same cooked composition, including Butchering prime cuts.
    for code in ('game:redmeat-cooked', 'game:bushmeat-cooked', 'butchering:primemeat-cooked'):
        cut = profile(code)
        fat = 4 * cut['PortionG'] * cut['Per100G']['fat'] / 100
        if int(.8 * fat / lump_fat) != 1 or cut['Per100G'] != meat['Per100G']:
            raise ValueError('Review rendered fat yield for ' + code)
    batch = 4 * meat['PortionG']
    dry = batch * (1 - meat['WaterGPer100G'] / 100) - lump_fat
    mass = dry / .8  # 20% final moisture
    result = copy.deepcopy(meat)
    result.update(Codes=['vsslssmod:cracklings'], Coverage='recipe', PortionG=mass / 3,
                  PortionBasis='Four cooked cuts less one rendered lump, dried to 20% moisture, split three ways',
                  Ingredients=['game:redmeat-raw'] * 4, WaterGPer100G=20)
    for field in ('SodiumMgPer100G', 'PotassiumMgPer100G'):
        result[field] *= batch / mass
    for field in ('Per100G', 'MicroPer100G'):
        result[field] = {k: v * batch / mass for k, v in meat[field].items()}
    result['Per100G']['fat'] -= lump_fat * 100 / mass
    foods.append(result)


def add_fish_bone(foods):
    # Explicit game portion for the separate skeleton left after filleting.
    # Keep the fillet's composition independent of this calcium source.
    bone = copy.deepcopy(next(p for p in foods if 'game:fish-cooked' in p['Codes']))
    bone.update(Codes=['vsslssmod:softfishbone'], Coverage='substitution', PortionG=20,
                Source='USDA SR Legacy NDB 15016 for residual cooked cod. Seraph skeleton model supplies calcium and moisture.',
                Ingredients=['game:bone-fish'], PortionBasis='20 g softened skeleton including 350 mg calcium',
                WaterGPer100G=68)
    bone['MicroPer100G']['calciumMg'] = 1750
    foods.append(bone)
