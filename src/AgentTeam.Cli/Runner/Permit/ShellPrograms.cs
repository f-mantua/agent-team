namespace AgentTeam.Cli.Runner.Permit;

/// <summary>
/// The programs a lead may answer for, each with the options that are known (010, contracts/delegation.md §2). A program or
/// an option that is not here is for the human; adding one here means that it neither runs a command given in its arguments
/// nor writes a file that its operands do not name.
/// </summary>
public sealed partial class Classifier
{
    static readonly ShellOptions Sums = new("b t z tag");

    /// <summary>They only read the files they name. Their operands are paths.</summary>
    static readonly Dictionary<string, ShellOptions> FileReaders = new(StringComparer.Ordinal)
    {
        ["cat"] = new("A b e E n s t T u v show-all number number-nonblank squeeze-blank version help"),
        ["head"] = new("# n= c= q v z lines= bytes= quiet verbose version help"),
        ["tail"] = new("# n= c= q v z f F lines= bytes= quiet verbose follow? version help"),
        ["ls"] = new("a A l h # 1 R r t S s d F G i n o p g c u X k m x Q B L H U v Z color? all almost-all human-readable recursive reverse sort= time= time-style= full-time group-directories-first directory classify? inode size version help"),
        ["wc"] = new("l w c m L lines words bytes chars max-line-length version help"),
        ["cmp"] = new("s l b n= i= silent quiet verbose print-bytes version help"),
        ["stat"] = new("c= f L t format= printf= dereference terse file-system version help"),
        ["tree"] = new("a d f i l p u g s h D F r t c U C n N Q q x v J X L= I= P= noreport dirsfirst gitignore du prune matchdirs ignore-case filelimit= version help"),
        ["less"] = new("# R r S N n F X i I e E M m q s version help"),
        ["more"] = new("# d f l p c s u version help"),
        ["file"] = new("b i L h k z s N 0 mime mime-type mime-encoding brief version help"),
        ["cut"] = new("d= f= c= b= s delimiter= fields= characters= bytes= complement only-delimited output-delimiter= version help"),
        ["realpath"] = new("e m s L P q z relative-to= relative-base= canonicalize-existing canonicalize-missing version help"),
        ["readlink"] = new("f e m n q v z canonicalize version help"),
        ["du"] = new("s h a c k m b x S L P 0 d= max-depth= summarize human-readable all total bytes exclude= version help"),
        ["md5sum"] = Sums, ["sha1sum"] = Sums, ["sha256sum"] = Sums, ["sha512sum"] = Sums, ["cksum"] = new(""),
        ["nl"] = new("b= n= w= s= v= i= h= f= version help"),
        ["od"] = new("c x b d o a v A= t= N= j= w= version help"),
        ["hexdump"] = new("C c b x d o v n= s="),
        ["strings"] = new("a f n= t= e= version help"),
        ["column"] = new("t s= N= o= c= x R= table separator= version help"),
        ["comm"] = new("# version help"), ["paste"] = new("d= s z delimiters= serial version help"),
        ["tac"] = new("version help"), ["rev"] = new("version help"), ["fold"] = new("w= s b width= spaces version help"),
        ["base64"] = new("d D i w= decode wrap= ignore-garbage version help"), ["df"] = new("h H T i k version help"),
        ["pwd"] = new("P L"), ["which"] = new("a"), ["type"] = new("a t p P f"),
        ["diff"] = new("# u U= q r N a b B w i y W= c C= E Z s d t T unified? context? brief recursive new-file side-by-side color? minimal " +
            "ignore-case ignore-all-space ignore-space-change ignore-blank-lines width= exclude= x= strip-trailing-cr label= text report-identical-files version help"),
    };

    /// <summary>Their operands are text or expressions, not files to open.</summary>
    static readonly HashSet<string> TextCommands = Set("echo printf true false tr seq basename dirname whoami id uname nproc date hostname sleep exit : wait return");

    static readonly ShellOptions FindOptions = new(
        "H L P -name= -iname= -path= -ipath= -wholename= -regex= -iregex= -type= -maxdepth= -mindepth= -not -o -or -a -and -print -print0 -printf= " +
        "-size= -mtime= -mmin= -ctime= -atime= -newer= -empty -prune -delete -perm= -user= -group= -ls -quit -true -false -readable -executable -mount -xdev -depth");

    static readonly ShellOptions JqOptions = new(
        "r n c e s S a M C j R raw-output null-input compact-output exit-status slurp sort-keys color-output monochrome-output join-output raw-input tab arg= argjson= indent= version help");

    /// <summary>They change the files their operands name.</summary>
    static readonly Dictionary<string, ShellOptions> FileWriters = new(StringComparer.Ordinal)
    {
        ["rm"] = new("r R f i I v d recursive force verbose dir interactive? one-file-system"), ["rmdir"] = new("p v parents verbose"),
        ["unlink"] = new(""), ["shred"] = new("u z v f n= remove? zero force iterations="),
        ["mv"] = new("f i n v u T b t= target-directory= force interactive no-clobber verbose update? no-target-directory backup?"),
        ["truncate"] = new("c r= s= size= reference= no-create"), ["tee"] = new("a i append ignore-interrupts"),
        ["touch"] = new("a c m h d= t= r= date= reference= no-create"), ["mkdir"] = new("p v m= parents mode= verbose"),
        ["chmod"] = new("R v c f r w x X s t recursive verbose changes quiet"), ["chown"] = new("R v c f h recursive verbose"),
        ["chgrp"] = new("R v c f h recursive verbose"), ["dd"] = new(""),
        ["cp"] = new("r R a f i n v u p P L H d s l b T t= recursive archive force interactive verbose target-directory= preserve? no-clobber update? parents symbolic-link link dereference no-dereference no-target-directory"),
        ["install"] = new("d D v C p T c b m= o= g= t= directory verbose mode= owner= group= target-directory= compare preserve-timestamps"),
        ["ln"] = new("s f n i r v T b t= symbolic force relative verbose no-dereference no-target-directory target-directory="),
        ["rsync"] = new("a v r n z h c u l p t g o D delete? delete-after exclude= include= archive verbose recursive dry-run checksum stats progress itemize-changes"),
    };

    /// <summary>Tools that build, test or check the project: they run its own code, as a script of the worktree does.</summary>
    static readonly Dictionary<string, ShellOptions> ProjectTools = new(StringComparer.Ordinal)
    {
        ["make"] = Make, ["gmake"] = Make,
        ["ninja"] = new("C= j= k= v n version"), ["cmake"] = new("S= B= G= j? build= target= config= parallel? install version"),
        ["ctest"] = new("j= R= E= V C= output-on-failure test-dir= parallel= version"),
        ["dotnet"] = new("c= f= r= v= o= -nologo -warnaserror? -maxcpucount? -m? configuration= framework= runtime= verbosity= output= no-build no-restore " +
            "no-incremental nologo self-contained? project= solution= launch-profile= no-launch-profile filter= filter-class= filter-method= filter-namespace= " +
            "filter-not-class= filter-not-method= filter-not-namespace= filter-trait= no-progress list-tests logger= results-directory= collect= " +
            "blame-hang-timeout= minimum-expected-tests= max-parallel-test-modules= report-trx verify-no-changes include= exclude= severity= no-hot-reload info list-sdks list-runtimes version help"),
        ["cargo"] = new("q v p= j= F= release all workspace all-targets all-features no-default-features features= package= bin= example= test= lib bins tests " +
            "examples doc no-deps no-run no-fail-fast verbose quiet offline locked frozen message-format= check target= profile= manifest-path= version help"),
        ["go"] = new("-v -race -cover -short -json -failfast -run= -bench= -benchmem -count= -timeout= -tags= -parallel= -coverprofile= -covermode= -coverpkg= -o= -x -n -a -l -w -s"),
        ["npm"] = new("s w= silent prefix= workspace= workspaces if-present all depth= json version help"),
        ["pnpm"] = Yarn, ["yarn"] = Yarn, ["bun"] = Yarn,
        ["pytest"] = new("q v s x l k= m= n= r= verbose quiet exitfirst maxfail= tb= durations= lf ff last-failed failed-first cov? cov-report= capture= collect-only co no-header timeout= version help"),
        ["unittest"] = new("v q f b k= s= p= verbose quiet failfast"),
        ["eslint"] = new("c= f= fix quiet ext= max-warnings= format= config= cache no-eslintrc version help"),
        ["prettier"] = new("w c l write check list-different config= version help"),
        ["tsc"] = new("p= b w project= build watch noEmit pretty? incremental skipLibCheck version help"),
        ["jest"] = Runner, ["vitest"] = Runner, ["mocha"] = Runner, ["rspec"] = new("f= e= format= example= fail-fast"), ["rake"] = new("T n t s q trace"),
        ["ruff"] = Python, ["black"] = Python, ["mypy"] = Python, ["flake8"] = Python, ["isort"] = Python, ["compileall"] = new("q f"), ["py_compile"] = new("q"),
        ["mvn"] = new("q B U o e pl= am -DskipTests -pl= -am version"), ["gradle"] = Gradle, ["gradlew"] = Gradle,
        ["gofmt"] = new("l w d s"), ["rustfmt"] = new("check edition="), ["just"] = new("l n q list dry-run quiet"),
    };

    static ShellOptions Make => new("# j? k B s n i w C= jobs? keep-going always-make silent quiet dry-run directory= no-print-directory version help");
    static ShellOptions Yarn => new("s r C= F= silent recursive filter= dir= cwd= if-present json version help");
    static ShellOptions Runner => new("t= i w testNamePattern= run watch coverage verbose silent ci bail? runInBand passWithNoTests reporter= grep= g= version help");
    static ShellOptions Python => new("q v l= line-length= check diff fix select= ignore= exclude= strict quiet verbose version help");
    static ShellOptions Gradle => new("q i s d x= offline no-daemon daemon console= stacktrace info quiet continue parallel tests= version help");

    /// <summary>The first word of these tools; another may name a program to run (`dotnet x` runs `dotnet-x`).</summary>
    static readonly Dictionary<string, HashSet<string>> ToolVerbs = new(StringComparer.Ordinal)
    {
        ["dotnet"] = Set("build test run format clean watch publish pack sln restore nuget tool workload package add new list user-secrets"),
        ["cargo"] = Set("build b test t run r check c bench clippy fmt doc clean tree metadata"),
        ["go"] = Set("build test run vet fmt clean list doc version mod env"),
        ["npm"] = Set("test t tst run run-script start stop restart ls list pack version help"),
        ["pnpm"] = Set("test t run start stop build lint format dev list ls why"), ["yarn"] = Set("test run start stop build lint format dev list why"),
        ["bun"] = Set("test run build"), ["ruff"] = Set("check format"),
    };

    /// <summary>`uv run x`: the rest of the line is a command.</summary>
    static readonly Dictionary<string, (string Verb, ShellOptions Options)> ToolRunners = new(StringComparer.Ordinal)
    {
        ["uv"] = ("run", new("q frozen locked no-sync offline quiet")), ["poetry"] = ("run", new("q n quiet no-interaction")),
        ["bundle"] = ("exec", new("")), ["pipenv"] = ("run", new("")),
    };
}
