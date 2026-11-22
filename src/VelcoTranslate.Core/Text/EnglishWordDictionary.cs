using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.IO;
using System.Reflection;

namespace VelcoTranslate.Core.Text;

/// <summary>
/// Gömülü İngilizce kelime listesi (dictionary) ile O(1) OOV (out-of-vocabulary) kontrolü.
/// Kullanım: IsKnownWord(token) -> true/false. İsteğe bağlı bir glossary sözlüğü,
/// özel isimlerin (game terms, character names) de bilindiği sayılmasını sağlar.
/// </summary>
public static class EnglishWordDictionary
{
    private static readonly FrozenSet<string> _words;

    // Gömülü minimal kelime listesi (Oyun altyazı metinlerinde sık geçen kelimeler + kısaltmalar).
    // Tam liste için embedded resource 'english_words.txt' desteklenir (bkü. Lisans: SCOWL, public-domain türev).
    private const string EmbeddedResourceName = "VelcoTranslate.Core.Resources.english_words.txt";

    static EnglishWordDictionary()
    {
        var list = new List<string>(DefaultWords);

        // Gömülü resource dosyasından ek kelimeleri yükle (varsa).
        try
        {
            var assembly = Assembly.GetExecutingAssembly();
            using var stream = assembly.GetManifestResourceStream(EmbeddedResourceName);
            if (stream != null)
            {
                using var reader = new StreamReader(stream);
                while (reader.ReadLine() is { } line)
                {
                    string word = line.Trim();
                    if (word.Length > 0)
                        list.Add(word);
                }
            }
        }
        catch
        {
            // Resource yoksa sadece default listesiyle devam et.
        }

        _words = list.ToFrozenSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Token'ın bilinen bir İngilizce kelime/terim olup olmadığını döndürür.
    /// glossary verildiğinde o terimler de bilindiği sayılır.
    /// </summary>
    public static bool IsKnownWord(string token, IReadOnlyDictionary<string, string>? glossary = null)
    {
        if (string.IsNullOrWhiteSpace(token)) return false;

        string t = token.Trim();
        if (_words.Contains(t)) return true;

        if (glossary != null)
        {
            if (glossary.ContainsKey(t)) return true;
            foreach (var value in glossary.Values)
            {
                if (string.Equals(value, t, StringComparison.OrdinalIgnoreCase)) return true;
            }
        }

        return false;
    }

    private static readonly string[] DefaultWords =
    {
        // Sıklıkla geçen işlevsel kelimeler
        "the","be","to","of","and","a","in","that","have","I","it","for","not","on","with","he","as","you","do","at",
        "this","but","his","by","from","they","we","say","her","she","or","an","will","my","one","all","would","there",
        "their","what","so","up","out","if","about","who","get","which","go","me","when","make","can","like","time","no",
        "just","him","know","take","people","into","year","your","good","some","could","them","see","other","than","then",
        "now","look","only","come","its","over","think","also","back","after","use","two","how","our","work","first","well",
        "way","even","new","want","because","any","these","give","day","most","us","is","was","are","been","has","had",
        "does","doesn","don't","doesn't","it's","i'm","you're","we're","they're","he's","she's","can't","won't","isn't",
        "aren't","wasn't","weren't","haven't","hasn't","hadn't","couldn't","shouldn't","wouldn't","mustn't","needn't",
        "let's","that's","who's","what's","where's","when's","why's","how's","i've","you've","we've","they've","i'd",
        "you'd","he'd","she'd","we'd","they'd","i'll","you'll","he'll","she'll","we'll","they'll",

        // Yaygın geri bildirim / arayüz kelimeleri
        "ok","okay","yes","no","yep","nope","sure","please","thanks","thank","hello","hi","hey","welcome","sorry","excuse",
        "wait","stop","go","run","walk","jump","look","see","watch","listen","hear","open","close","lock","key","door",
        "gate","light","dark","night","day","morning","evening","morning","afternoon","sun","moon","star","sky","water",
        "fire","earth","air","wind","stone","metal","wood","tree","leaf","grass","flower","fruit","food","bread","meat",
        "cat","dog","wolf","bear","lion","tiger","horse","cow","pig","sheep","deer","fox","snake","spider",
        "eat","clay","level",
        "fish","bird",
        "man","woman","boy","girl","child","kid","baby","father","mother","son","daughter","brother","sister","friend",
        "enemy","ally","hero","villain","king","queen","prince","princess","knight","soldier","warrior","mage","wizard",
        "witch","dragon","elf","dwarf","orc","goblin","troll","giant","ghost","spirit","demon","angel","god","goddess",
        "sword","shield","armor","bow","arrow","staff","wand","potion","ring","amulet","chest","key","map","book","paper",
        "pen","ink","coin","gold","silver","gem","diamond","ruby","emerald","sapphire","gold","treasure","loot","reward",
        "quest","mission","task","job","work","duty","order","command","request","help","aid","rescue","save","kill",
        "fight","battle","war","peace","truce","alliance","treaty","promise","oath","vow","curse","blessing","spell",
        "magic","power","strength","weakness","health","life","death","birth","grow","decay","rot","heal","hurt","pain",
        "wound","scar","blood","flesh","bone","skin","heart","mind","soul","spirit","body","hand","foot","leg","arm",
        "head","eye","ear","nose","mouth","tongue","tooth","hair","nail","finger","toe","knee","elbow","shoulder","neck",
        "back","chest","belly","waist","hip","thigh","calf","ankle","wrist","palm","fist","thumb","lip","cheek","chin",
        "beard","mustache","smile","laugh","cry","tear","scream","shout","whisper","voice","sound","noise","silence",
        "quiet","loud","soft","hard","smooth","rough","sharp","dull","bright","dim","clear","cloudy","foggy","rainy",
        "snowy","windy","stormy","hot","cold","warm","cool","freezing","boiling","wet","dry","clean","dirty","fresh",
        "stale","old","new","young","ancient","modern","future","past","present","forever","never","always","sometimes",
        "often","rarely","seldom","usually","normally","probably","possibly","certainly","definitely","maybe","perhaps",
        "surely","absolutely","completely","totally","partly","mostly","nearly","almost","quite","rather","fairly",
        "very","too","so","such","enough","more","most","less","least","few","many","much","little","some","any","all",
        "none","both","either","neither","each","every","other","another","same","different","several","few","many",
        "own","self","myself","yourself","himself","herself","itself","ourselves","yourselves","themselves",
        "here","there","where","when","why","how","what","which","who","whom","whose","this","that","these","those",
        "here","there","above","below","under","over","between","among","through","during","before","after","since",
        "until","while","once","twice","thrice","again","back","away","forth","forward","backward","up","down","left",
        "right","north","south","east","west","near","far","close","distant","inside","outside","within","without",
        "in","out","on","off","at","by","for","from","of","with","without","about","against","along","around","among",
        "around","at","before","behind","below","beneath","beside","between","beyond","but","despite","down","during",
        "except","for","from","in","inside","into","like","near","of","off","on","onto","out","outside","over","past",
        "regarding","round","since","through","throughout","to","toward","under","underneath","until","up","upon",
        "with","within","without","versus","via","amid","amongst","per","plus","minus","times","divided","equals",

        // Yaygın kısaltmalar ve söylemler
        "hmm","shh","uh","um","er","ah","oh","wow","oops","ugh","ew","yay","boo","hey","yo","sup","wassup","gonna","wanna",
        "gotta","kinda","sorta","outta","lemme","gimme","dunno","ain't","coulda","shoulda","woulda","musta","oughta",
        "don't","it's","i'm","you're","we're","they're","he's","she's","can't","won't","isn't","aren't","wasn't","weren't",
        "haven't","hasn't","hadn't","couldn't","shouldn't","wouldn't","mustn't","needn't","let's","that's","who's",
        "what's","where's","when's","why's","how's","i've","you've","we've","they've","i'd","you'd","he'd","she'd","we'd",
        "they'd","i'll","you'll","he'll","she'll","we'll","they'll",

        // Renkler, yönler, sayılar
        "red","blue","green","yellow","orange","purple","pink","black","white","gray","grey","brown","silver","gold",
        "one","two","three","four","five","six","seven","eight","nine","ten","eleven","twelve","thirteen","fourteen",
        "fifteen","sixteen","seventeen","eighteen","nineteen","twenty","thirty","forty","fifty","sixty","seventy",
        "eighty","ninety","hundred","thousand","million","billion","first","second","third","fourth","fifth","sixth",
        "seventh","eighth","ninth","tenth","last","next","previous","previous","other","another","single","double",
        "triple","half","quarter","third","whole","entire","full","empty","bare","naked","bare","plain","simple",
        "easy","hard","difficult","tough","simple","complex","complicated","plain","clear","obvious","certain","sure",
        "uncertain","unsure","doubtful","sure","positive","negative","neutral","normal","strange","weird","odd","even",
        "regular","irregular","common","rare","unique","special","ordinary","normal","standard","regular","generic",
        "specific","particular","general","local","global","universal","national","international","foreign","domestic",
        "internal","external","private","public","open","closed","locked","unlocked","secure","unsafe","safe","danger",
        "dangerous","risky","safe","secure","protected","exposed","hidden","visible","invisible","seen","unseen",
        "known","unknown","familiar","strange","familiar","unfamiliar","recognized","unrecognized","identified",
        "unidentified","named","unnamed","labeled","unlabeled","tagged","untagged","marked","unmarked","signed",
        "unsigned","stamped","unstamped","sealed","unsealed","wrapped","unwrapped","packed","unpacked","loaded",
        "unloaded","filled","empty","full","complete","incomplete","finished","unfinished","done","undone","started",
        "stopped","paused","resumed","continued","ended","begun","begun","started","launched","opened","closed",
        "broken","fixed","repaired","damaged","destroyed","created","made","built","constructed","designed","planned",
        "plotted","written","read","said","told","spoken","talked","called","named","labeled","marked","signed",
        "drawn","painted","colored","filled","erased","deleted","removed","added","inserted","placed","put","set",
        "laid","stood","sat","ran","walked","jumped","flew","swam","drove","rode","went","came","left","arrived",
        "entered","exited","stayed","remained","waited","watched","looked","saw","seen","heard","listened","felt",
        "touched","held","grabbed","took","gave","received","sent","brought","carried","pushed","pulled","lifted",
        "dropped","threw","caught","kicked","hit","struck","beat","won","lost","tied","drew","scored","passed",
        "failed","succeeded","tried","attempted","tested","checked","verified","confirmed","proved","disproved",
        "shown","displayed","revealed","hidden","concealed","covered","uncovered","exposed","found","lost",
        "searched","looked","searched","hunted","tracked","followed","led","guided","directed","managed","controlled",
        "ruled","governed","led","commanded","ordered","asked","requested","demanded","begged","pleaded","prayed",
        "hoped","wished","wanted","needed","required","demanded","expected","anticipated","predicted","forecast",
        "planned","scheduled","arranged","organized","prepared","ready","willing","able","unable","capable","incapable",
        "skilled","unskilled","talented","gifted","smart","clever","wise","foolish","stupid","ignorant","knowledgeable",
        "educated","learned","trained","experienced","novice","beginner","expert","master","professional","amateur",
        "rich","poor","wealthy","broke","expensive","cheap","free","costly","valuable","worthless","priceless",
        "cheap","dear","affordable","reasonable","fair","unfair","just","unjust","right","wrong","correct","incorrect",
        "true","false","real","fake","genuine","artificial","natural","synthetic","organic","chemical","physical",
        "mental","spiritual","emotional","logical","illogical","rational","irrational","sane","insane","mad","crazy",
        "normal","abnormal","regular","irregular","standard","nonstandard","typical","atypical","usual","unusual",
        "common","uncommon","ordinary","extraordinary","special","normal","regular","average","mediocre","excellent",
        "good","bad","better","worse","best","worst","great","terrible","awful","wonderful","amazing","incredible",
        "fantastic","superb","outstanding","remarkable","notable","noteworthy","significant","minor","major","primary",
        "secondary","tertiary","main","chief","principal","leading","top","highest","lowest","top","bottom","upper",
        "lower","inner","outer","central","peripheral","middle","center","side","front","back","rear","fore","hind",
        "left","right","straight","curved","bent","twisted","turned","rounded","square","triangular","rectangular",
        "circular","oval","flat","round","thin","thick","wide","narrow","broad","slim","fat","skinny","tall","short",
        "long","brief","huge","tiny","small","large","big","enormous","gigantic","massive","immense","vast","little",
        "petite","compact","spacious","roomy","cramped","tight","loose","free","bound","tied","fast","slow","quick",
        "rapid","swift","speedy","hasty","urgent","immediate","instant","delayed","late","early","punctual","on time",
        "prompt","swift","speedy","rapid","quick","fast","slow","sluggish","leisurely","gradual","sudden","abrupt",
        "immediate","instant","instantaneous","delayed","postponed","deferred","scheduled","planned","planned",
        "planned","scheduled","arranged","organized","prepared","ready","set","go","start","begin","commence","initiate",
        "launch","open","close","shut","end","finish","complete","conclude","terminate","stop","halt","pause","resume",
        "continue","proceed","advance","retreat","withdraw","return","come","go","leave","depart","arrive","enter",
        "exit","pass","cross","overcome","surpass","exceed","reach","approach","near","touch","feel","sense","perceive",
        "notice","observe","watch","see","look","view","see","hear","listen","taste","smell","sniff","kiss","hug",
        "embrace","hold","grip","grasp","seize","catch","capture","trap","snare","net","hook","line","sinker","bait",
        "fish","hunt","track","trail","follow","chase","pursue","run","walk","stroll","wander","roam","drift","float",
        "swim","dive","sink","rise","climb","fall","drop","jump","leap","hop","skip","dance","spin","turn","roll",
        "slide","slip","slide","creep","crawl","walk","run","sprint","jog","race","compete","contest","challenge",
        "fight","battle","war","struggle","strive","strive","attempt","try","endeavor","work","labor","toil","slave",
        "serve","help","assist","aid","support","back","endorse","approve","accept","reject","refuse","deny","grant",
        "allow","permit","enable","empower","authorize","license","certify","approve","accept","reject","deny","refuse",
        "decline","reject","repel","resist","oppose","fight","battle","contest","challenge","dispute","argue","debate",
        "discuss","talk","speak","say","tell","ask","question","query","inquire","wonder","ponder","think","consider",
        "contemplate","reflect","meditate","study","learn","teach","train","educate","school","coach","mentor","guide",
        "lead","direct","manage","administer","supervise","oversee","monitor","watch","guard","protect","defend",
        "shield","cover","hide","conceal","mask","disguise","camouflage","reveal","show","display","exhibit","present",
        "offer","give","grant","award","grant","bestow","donate","contribute","supply","provide","deliver","send",
        "mail","post","ship","transport","carry","bear","hold","keep","retain","maintain","preserve","save","store",
        "save","keep","hold","retain","maintain","sustain","support","uphold","back","endorse","approve","sanction",
        "authorize","permit","allow","enable","empower","authorize","license","certify","approve","validate","verify",
        "confirm","establish","prove","demonstrate","show","illustrate","explain","describe","detail","outline",
        "summarize","brief","report","record","document","log","register","enroll","enlist","join","enter","access",
        "enter","access","use","utilize","employ","apply","operate","run","work","function","operate","perform",
        "execute","accomplish","achieve","attain","reach","gain","earn","win","secure","obtain","get","acquire",
        "receive","accept","take","catch","capture","seize","grab","grasp","hold","keep","retain","save","store",
        "deposit","invest","spend","pay","cost","price","value","worth","merit","deserve","earn","gain","profit",
        "benefit","help","aid","assist","serve","support","back","endorse","approve","favor","prefer","choose",
        "select","pick","opt","decide","determine","resolve","settle","conclude","finish","end","stop","cease",
        "quit","leave","abandon","forsake","desert","reject","refuse","deny","decline","reject","repudiate","disown",
        "disavow","disclaim","renounce","abdicate","resign","quit","leave","depart","go","exit","escape","flee",
        "fly","run","escape","escape","avoid","evade","dodge","shun","eschew","shirk","neglect","ignore","overlook",
        "miss","skip","omit","exclude","include","contain","hold","comprise","consist","involve","entail","require",
        "need","want","desire","wish","want","crave","long","yearn","hunger","thirst","starve","feed","eat","drink",
        "consume","devour","swallow","chew","bite","taste","sip","gulp","swig","drink","swallow","eat","feed","nourish",
        "sustain","maintain","support","keep","hold","retain","save","reserve","preserve","protect","defend","guard",
        "shield","cover","shelter","house","home","dwelling","residence","place","spot","site","location","position",
        "spot","place","area","region","zone","district","sector","quarter","neighborhood","community","society",
        "culture","civilization","world","earth","globe","planet","star","sun","moon","sky","heaven","hell","universe",
        "cosmos","galaxy","space","void","vacuum","nothing","something","anything","everything","all","none","some",
        "any","many","much","few","little","several","numerous","countless","endless","infinite","finite","limited",
        "unlimited","boundless","immense","vast","huge","enormous","gigantic","colossal","monumental","massive",
        "giant","large","big","small","tiny","little","miniature","mini","micro","macro","mega","super","ultra","hyper",
        "over","under","above","below","beneath","over","under","beneath","over","under","over","under","above","below"
    };
}
