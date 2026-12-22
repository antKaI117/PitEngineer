using System.Text.Json;
using RaceEngineer.Core;
using RaceEngineer.Application;
using RaceEngineer.Persistence;

internal static class DatabaseTests
{
    private static readonly Dictionary<string,ToolResult> Empty=new();
    private static RaceSnapshot Frame() => new()
    {
        IsConnected=true, IsSimulated=true, Lap=5, PlayerCarIndex=0, PlayerClassId=8, ClassPosition=3,
        SessionType="Race",SessionName="Race",ActiveDriverUserId=73461,FuelLiters=24.3,
        Opponents=[new(4,2,2,5,.6,2.1,96,false,"GT",8,"77","PRIVATE DRIVER",DriverUserId:888)]
    };

    private static void Check(bool valid,string message)
    {
        if (!valid) throw new Exception(message);
    }
    private static void Seed(RaceDatabase db,RaceSnapshot frame)
    {
        int n=0;
        foreach (double seconds in new[]{96.2,96.4,96.9})
        {
            ++n;
            foreach (int car in new[]{0,4})
            {
                CarLapSummary lap=new(car,n,1,n,seconds+car,true,"Hard",car==0?73461:888,"PRIVATE DRIVER",
                    null,null,null,0,false,frame.Timestamp);
                db.RecordLap(lap);
                db.RecordLap(lap);
                db.RecordPass(new(car,n,"T1",car==0?2.4:2.1,frame.Timestamp,false));
            }
        }
    }
    private static string Folder()=>Directory.CreateTempSubdirectory("PitEngineer-").FullName;
    public static async Task Storage()
    {
        string root=Folder();
        await using var db=new RaceDatabase(root);
        var frame=Frame();
        db.Observe(frame);
        db.Observe(frame);
        Seed(db,frame);
        async Task<RaceQueryResult> Read(string sql)=>await db.ReadAsync(db.Version!,frame,Empty,sql,default);
        var r=await Read("SELECT AVG(lap_ms),COUNT(*) FROM v_player_laps WHERE valid=1");
        Check(Convert.ToDouble(r.Rows[0][0])==96500 && Convert.ToInt32(r.Rows[0][1])==3,"average/duplicates");
        var combined=await Read("""
            SELECT c.turn_id,COUNT(*) samples,AVG(c.player_ms-c.rival_ms) loss_ms FROM v_matched_corners c
            JOIN v_cars_now r ON r.entry_id=c.rival_id
            WHERE r.is_class_ahead=1 AND c.comparable_lap_rank<=5 AND c.reliable=1
            GROUP BY c.turn_id HAVING COUNT(*)>=3 ORDER BY loss_ms DESC LIMIT 1
            """);
        Check(combined.Rows.Count==1 && Convert.ToDouble(combined.Rows[0][2])==300,"memory+disk join");
        var ranked=await Read("""
            WITH t AS (SELECT driver_id,lap_ms,ROW_NUMBER() OVER(PARTITION BY driver_id ORDER BY lap_ms) rn
             FROM v_laps WHERE valid=1) SELECT driver_id,AVG(lap_ms) avg_ms FROM t
             WHERE rn<=3 GROUP BY driver_id HAVING COUNT(*)=3 ORDER BY avg_ms
            """);
        Check(ranked.Rows.Count==2 && Convert.ToDouble(ranked.Rows[0][1])==96500,"ranking");
        var first=db.Version!;
        frame=frame with { IsReplay=true,Timestamp=frame.Timestamp.AddSeconds(1) };
        db.Observe(frame);
        Check(first.Run!=db.Version!.Run && (await Read("SELECT lap_no FROM v_laps")).Rows.Count==0,"replay isolation");
        Check(Directory.GetFiles(root,"race.db",SearchOption.AllDirectories).Length==2,"physical databases");
    }

    public static async Task Guards()
    {
        await using var db=new RaceDatabase(Folder());
        var frame=Frame();
        db.Observe(frame);
        async Task<RaceQueryResult> Read(string sql)=>await db.ReadAsync(db.Version!,frame,Empty,sql,default);
        foreach (var sql in new[]{"SELECT * FROM hist.sqlite_master","SELECT * FROM hist._pe_laps","PRAGMA database_list",
            "SELECT 1; SELECT 2","SELECT load_extension('x')","DELETE FROM v_laps","ATTACH ':memory:' AS x",
            "WITH x AS (SELECT 1) UPDATE v_player_now SET lap_no=20",
            "WITH RECURSIVE t(i) AS (VALUES(0) UNION ALL SELECT i+1 FROM t WHERE i<101) SELECT * FROM t"})
        {
            try { await Read(sql); throw new Exception("Should refuse: "+sql); }
            catch(InvalidDataException) { }
        }
        try
        {
            await Read("WITH RECURSIVE n(i) AS (VALUES(1) UNION ALL SELECT i+1 FROM n) SELECT sum(i) FROM n");
            throw new Exception("missing timeout");
        }
        catch(TimeoutException) { }
        Check((await Read("SELECT fuel_l FROM v_player_now")).Rows.Count==1,"reader recovery");
    }

    public static async Task Recovery()
    {
        var root=Folder();
        var frame=Frame() with { IsSimulated=false,SessionId=919,SubSessionId=123,SessionTimeSeconds=55 };
        var db=new RaceDatabase(root);
        db.Observe(frame);
        Seed(db,frame);
        await db.FlushAsync();
        var active=(await db.ListAsync()).Single();
        Check(active.Busy,"live archive must be locked");
        await db.DisposeAsync();
        var archive=(await db.ListAsync()).Single();
        Check(!archive.Busy,"closed archive");
        var destination=Path.Combine(root,"export.db");
        await db.ExportAsync(archive,destination);
        Check(new FileInfo(destination).Length>0,"consistent export");
        await using (var recovery=new RaceDatabase(root))
        {
            var next=frame with { Timestamp=frame.Timestamp.AddSeconds(1),SessionTimeSeconds=56 };
            recovery.Observe(next);
            var result=await recovery.ReadAsync(recovery.Version!,next,Empty,
                "SELECT (SELECT COUNT(lap_no) FROM v_previous_laps),(SELECT COUNT(lap_no) FROM v_laps)",default);
            Check(Convert.ToInt64(result.Rows[0][0])==6 && Convert.ToInt64(result.Rows[0][1])==0,"resume without duplicate laps");
            var before=recovery.Version!;
            recovery.Disconnect();
            recovery.Observe(next);
            Check(before.Run!=recovery.Version!.Run,"disconnect must invalidate queries");
        }
        // Create an isolated closed file. Editing only the main header of a WAL database
        // would not change the effective user_version stored in its committed WAL.
        var other=Folder();
        var target=Directory.CreateDirectory(Path.Combine(other,"live",archive.Id));
        var file=Path.Combine(target.FullName,"race.db");
        File.Copy(destination,file);
        using (var stream=File.OpenWrite(file))
        {
            stream.Position=63; // Set file-header user_version on this synthetic fixture only.
            stream.WriteByte(99);
        }
        await using var future=new RaceDatabase(other);
        future.Observe(frame);
        await future.FlushAsync();
        Check(future.Warning!=null && File.ReadAllBytes(file)[63]==99,"future database must not be migrated");
    }

    public static async Task Radio()
    {
        var db=new RaceDatabase(Folder());
        var s=Frame();
        var model=new Scripted();
        await using var app=new RaceInteractionCoordinator(()=>s,provider:model,database:db);
        app.Observe(s);
        Seed(db,s);
        async Task<EngineerReply> Ask(string q,string language,params string[] outputs)
        {
            s=s with {Timestamp=DateTimeOffset.UtcNow};
            app.Observe(s);
            model.Outputs=new(outputs);
            var reply=await app.AnswerDriverQuestionAsync(q,s,true,language);
            Check(model.Outputs.Count==0,"unexpected model call count: "+reply.ModelFailure);
            return reply;
        }
        s=s with { TrackSurface=3, SpeedMs=50, TeamIncidentCount=4, IncidentLimit=17 };
        var speed=await Ask("Top speed this lap?", "en", """{"refs":["TopSpeed"]}""");
        Check(speed.UsedCloudModel && speed.Answer.Contains("180.0") && speed.Answer.Contains("This lap"), speed.Answer);
        var incidents=await Ask("How many more incident points until the limit?", "en");
        Check(!incidents.UsedCloudModel && incidents.Answer.Contains("13") && incidents.ModelFailure==null, incidents.Answer);
        var feedback=await Ask("The rear is sliding", "en");
        Check(feedback.ToolResult.ToolName=="driver_feedback" && feedback.ModelFailure==null, feedback.Answer);
        var phase=await Ask("On exit", "en");
        Check(phase.ToolResult.Fields.GetValueOrDefault("phase") as string=="exit", phase.Answer);
        var gap=await Ask("我和第一差多少？","zh-HK","""{"refs":["CarAhead"],"answer":"P2 領先你 2.1 秒。"}""");
        Check(gap.Answer.Contains("P1") && !gap.Answer.Contains("P2"),gap.Answer);
        var q=await Ask("Average last three valid laps?","en",
            """{"tool":"sql","sql":"SELECT AVG(lap_ms) AS avg_ms, COUNT(lap_ms) AS samples FROM (SELECT lap_ms FROM v_player_laps WHERE valid=1 ORDER BY lap_no DESC LIMIT 3)","samples":3,"window":"recent_valid"}""",
            """{"refs":["avg_ms"],"answer":"Average 1:36.500. Box now."}""");
        Check(q.Answer.Contains("1:36.500") && !q.Answer.Contains("Box") && q.UsedCloudModel,q.Answer+q.ModelFailure);
        var wrongWindow=await Ask("Average last two valid laps?","en",
            """{"tool":"sql","sql":"SELECT AVG(lap_ms) AS avg_ms, COUNT(*) AS samples FROM (SELECT lap_ms FROM v_player_laps WHERE valid=1 ORDER BY lap_no ASC LIMIT 2)","samples":2,"window":"recent_valid"}""");
        Check(!wrongWindow.UsedCloudModel && wrongWindow.ModelFailure=="window_mismatch",wrongWindow.ModelFailure??wrongWindow.Answer);
        var list=await Ask("最近三圈排除黃旗和進出站後哪幾圈最快？","zh-HK",
            """{"tool":"sql","sql":"WITH recent AS (SELECT lap_no,lap_ms,yellow,in_lap,out_lap FROM v_player_laps WHERE completed=1 ORDER BY lap_no DESC LIMIT 3) SELECT lap_no,lap_ms FROM recent WHERE yellow=0 AND in_lap=0 AND out_lap=0 AND lap_ms>0 ORDER BY lap_ms,lap_no LIMIT 5"}""",
            """{"refs":["selected_laps"]}""");
        Check(list.Answer.Contains("1:36.200") && list.Answer.Contains("1:36.900"),list.Answer);
        var forged=await Ask("最近三圈？","zh-HK",
            """{"tool":"sql","sql":"SELECT 123 AS avg_ms, 3 AS samples","samples":3,"window":"recent_valid"}""");
        Check(!forged.UsedCloudModel && !forged.Answer.Contains("123"),"forged answer");
        var corner=await Ask("前車在哪個彎優勢最大？","zh-HK",
            """{"tool":"sql","sql":"SELECT turn_id,AVG(player_ms-rival_ms) loss_ms,COUNT(*) samples FROM v_matched_corners WHERE is_class_ahead=1 AND reliable=1 AND comparable_lap_rank<=5 GROUP BY turn_id HAVING COUNT(*)>=3 ORDER BY loss_ms DESC LIMIT 1"}""",
            """{"refs":["corner_loss"],"answer":"We are faster."}""");
        Check(corner.Answer.Contains("0.300") && corner.Answer.Contains("T1"),corner.Answer);
        var forgedFromView=await Ask("最近三圈？","zh-HK",
            """{"tool":"sql","sql":"SELECT 123 AS avg_ms, 3 AS samples FROM v_player_laps LIMIT 1"}""");
        Check(!forgedFromView.UsedCloudModel && !forgedFromView.Answer.Contains("123"),"forged constant from view");
        s=s with { SessionTimeRemainingSeconds=7885.5, LapsRemaining=null };
        var remTime=await Ask("比賽還剩多少時間？","zh-CN",
            """{"refs":["time_remaining"],"answer":"比赛还剩约 2 小时 11 分钟。"}""");
        Check(remTime.UsedCloudModel && remTime.Answer.Contains("2 小时 11 分钟"),"remaining time wording: "+remTime.Answer);
        var sqlState=await Ask("How much time is left in the race?","en",
            """{"tool":"sql","sql":"SELECT remaining_s FROM v_race_state"}""",
            """{"refs":["sql_result"],"answer":"About 2 hours 11 minutes remain in the race."}""");
        Check(sqlState.UsedCloudModel && sqlState.Answer.Contains("2 hours 11 minutes"),"generic v_race_state SQL: "+sqlState.Answer);
        var unavailable=await Ask("What's my brake bias?","en",
            """{"refs":[],"answer":"Brake bias is currently unavailable."}""");
        Check(unavailable.UsedCloudModel && unavailable.ModelFailure==null && unavailable.Answer.Contains("unavailable"),
            "clean unavailable answer: "+unavailable.ModelFailure+" "+unavailable.Answer);
        var unavailableInvented=await Ask("What's my brake bias?","en",
            """{"refs":[],"answer":"Brake bias is 56.5 percent."}""");
        Check(!unavailableInvented.Answer.Contains("56.5"),"invented number with empty refs");
        var zeroFuelSpectator=s with { FuelLiters=0, FuelPercent=0, FuelUsePerHour=0, SpeedMs=55 };
        Check(FuelTelemetry.EffectiveFuelLiters(zeroFuelSpectator, false) is null,"spectator zero fuel must be unknown");
        Check(FuelTelemetry.EffectiveFuelLiters(zeroFuelSpectator, true)==0,"observed empty tank after positive fuel stays zero");
        Check(new EngineerSettings().PreAudioDelayMilliseconds==300,"pre-audio default should be 300ms");
        var pit=await Ask("Should I pit now?","en","""{"refs":["ShouldPit"],"answer":"Box now."}""");
        Check(!pit.Answer.Contains("Box now"),"unverified strategy");
        var alarm=await Ask("Alert me when the rear gap is 1.5 seconds","en","""{"tool":"schedule","seconds":1.5}""");
        Check(alarm.ToolResult.ToolName=="schedule","schedule");
        var rank=await Ask("Rank each driver's three fastest laps","en",
            """{"tool":"sql","sql":"WITH t AS (SELECT driver_id,lap_ms,ROW_NUMBER() OVER (PARTITION BY driver_id ORDER BY lap_ms) r FROM v_laps WHERE valid=1) SELECT driver_id,AVG(lap_ms) avg_ms,COUNT(*) samples FROM t WHERE r<=3 GROUP BY driver_id HAVING COUNT(*)=3 ORDER BY avg_ms"}""",
            """{"refs":["driver1","driver2"]}""");
        Check(rank.Answer.Contains("1:36.500") && rank.Answer.Contains("1:40.500"),rank.Answer);
        var raw=await Ask("How much fuel?","en","not json");
        Check(!raw.UsedCloudModel && !raw.Answer.Contains("not json"),"invalid JSON");
        model.WhenAsked=()=>app.Disconnect();
        var disconnected=await Ask("Fuel?","en","""{"refs":["fuel_now"],"answer":"24.3 liters."}""");
        Check(!disconnected.Answer.Contains("24.3"),"late reply");
    }

    public static async Task FlexibleStatistics()
    {
        var db = new RaceDatabase(Folder());
        var s = Frame() with { Lap = 21 };
        var model = new Scripted();
        await using var app = new RaceInteractionCoordinator(() => s, provider: model, database: db);
        app.Observe(s);
        for (int n = 1; n <= 20; ++n)
        {
            foreach (int car in new[] { 0, 4 })
            {
                // Outliers on the slow side make the trimmed and untrimmed means different.
                double time = 90 + n * .1 + (n > 17 ? 10 : 0) + car;
                db.RecordLap(new(car, n, n <= 10 ? 1 : 2, (n - 1) % 10 + 1, time, true, "Dry",
                    car == 0 ? 73461 : 888, "PRIVATE DRIVER", null, null, null, 0, false, s.Timestamp));
                db.RecordPass(new(car, n, "T1", car == 0 ? 2.4 : n > 15 ? 2.1 : 2.4, s.Timestamp, false));
                db.RecordPass(new(car, n, "T2", car == 0 ? 2.4 : 2.2, s.Timestamp, false));
            }
        }

        async Task<EngineerReply> Ask(string question, string sql, string answer = "", bool reject = false)
        {
            s = s with { Timestamp = DateTimeOffset.UtcNow };
            app.Observe(s);
            model.Outputs = new([JsonSerializer.Serialize(new { tool = "sql", sql }),
                JsonSerializer.Serialize(new { refs = new[] { "sql_result" }, answer })]);
            var reply = await app.AnswerDriverQuestionAsync(question, s, true, "en");
            Check(reject ? !reply.UsedCloudModel && model.Outputs.Count == 1 :
                reply.UsedCloudModel && model.Outputs.Count == 0,
                question + ": " + reply.ModelFailure + " / " + reply.Answer);
            return reply;
        }

        const string trimmed = """
            WITH recent AS (SELECT lap_no, lap_ms FROM v_player_laps WHERE valid=1 AND completed=1
                ORDER BY lap_no DESC LIMIT 20),
            ranked AS (SELECT *, ROW_NUMBER() OVER (ORDER BY lap_ms,lap_no) AS rn, COUNT(*) OVER () AS total FROM recent)
            SELECT AVG(lap_ms) AS trimmed_pace_ms, COUNT(*) AS samples
            FROM ranked WHERE total=20 AND rn BETWEEN 4 AND total-3
            """;
        const string spoken = "Your average over the remaining 14 laps was 1:31.050.";
        var mean = await Ask("最近20個有效圈去掉最快和最慢各3圈，平均是多少？", trimmed, spoken);
        Check(mean.Answer == spoken, "trimmed average / custom alias: " + mean.Answer);
        await Ask("最近30個有效圈去掉最快和最慢各3圈，平均是多少？", trimmed, reject: true);
        await Ask("Last 5 valid laps average?", "SELECT AVG(lap_ms) FROM (SELECT lap_ms FROM v_player_laps WHERE valid=1 ORDER BY lap_no ASC LIMIT 5)", reject: true);
        var corrected = await Ask("Trim both ends and average the rest.", trimmed, "Your average was 1:32.550. Box now.");
        Check(corrected.Answer.Contains("1:31.050") && !corrected.Answer.Contains("Box"), corrected.Answer);

        var drivers = await Ask("Rank each driver's four fastest laps.", """
            WITH ranked AS (SELECT driver_id,lap_ms,ROW_NUMBER() OVER (PARTITION BY driver_id ORDER BY lap_ms) rn
                FROM v_laps WHERE valid=1)
            SELECT driver_id,AVG(lap_ms) avg_ms,COUNT(*) samples FROM ranked WHERE rn<=4
            GROUP BY driver_id HAVING COUNT(*)=4 ORDER BY avg_ms
            """);
        Check(drivers.Answer.Contains("1:30.250") && drivers.Answer.Contains("1:34.250") &&
            !drivers.Answer.Contains("three"), drivers.Answer);
        var stints = await Ask("Compare my stint averages.", """
            SELECT l.stint,AVG(l.lap_ms) AS pace_ms, COUNT(*) AS samples
            FROM v_player_laps l JOIN v_entries e USING(entry_id) WHERE l.valid=1
            GROUP BY l.stint ORDER BY l.stint
            """);
        Check(stints.Answer.Contains("Stint 1") && stints.Answer.Contains("1:30.550") &&
            stints.Answer.Contains("Stint 2") && stints.Answer.Contains("1:34.550"), stints.Answer);
        await Ask("Last 30 valid laps average?", "SELECT AVG(lap_ms) FROM v_player_laps WHERE valid=1", reject: true);
        await Ask("My average?", "SELECT AVG(lap_ms), COUNT(*)+1 AS samples FROM v_player_laps", reject: true);

        const string corners = """
            SELECT turn_id,AVG(player_ms-rival_ms) loss_ms,COUNT(*) samples FROM v_matched_corners
            WHERE is_class_ahead=1 AND reliable=1 AND comparable_lap_rank<=10
            GROUP BY turn_id HAVING COUNT(*)>=3 ORDER BY loss_ms DESC LIMIT 1
            """;
        var five = await Ask("Where am I losing the most to the car ahead?", corners.Replace("<=10", "<=5"));
        var ten = await Ask("前車最近10圈在哪個彎優勢最大？", corners, "We are faster at T2 by 0.200 seconds.");
        Check(five.Answer.Contains("T1") && five.Answer.Contains("0.300"), five.Answer);
        Check(ten.Answer.Contains("T2") && ten.Answer.Contains("0.200") && !ten.Answer.Contains("We are faster"), ten.Answer);
        const string correct = "The car ahead is 0.200 seconds faster through T2.";
        var natural = await Ask("Which corner over the last ten laps?", corners.Replace("loss_ms", "delta_ms"), correct);
        Check(natural.Answer == correct, natural.Answer);
        await Ask("後車最近十圈在哪個彎佔優？", corners, reject: true);
        var race = await Ask("Compare the car ahead over the whole race.", corners.Replace(" AND comparable_lap_rank<=10", ""));
        Check(race.Answer.Contains("20 laps") && race.Answer.Contains("T2"), race.Answer);
        await Ask("前車最近10圈在哪個彎優勢最大？", corners.Replace("<=10", "<=5"), reject: true);
        await Ask("Where is the car ahead faster?", corners.Replace("<=10", "<=2").Replace(">=3", ">=1"), reject: true);
        await Ask("My average?", "SELECT AVG(123456) avg_ms, COUNT(*) samples FROM v_player_laps", reject: true);
        await Ask("My average?", "WITH f AS (SELECT 123456 AS lap_ms FROM v_player_laps) SELECT AVG(lap_ms) avg_ms FROM f", reject: true);
    }

    public static async Task Acknowledgements()
    {
        var db=new RaceDatabase(Folder());
        var s=Frame();
        var model=new Scripted();
        await using var app=new RaceInteractionCoordinator(()=>s,provider:model,database:db);
        app.Observe(s);
        Seed(db,s);
        int turns=0;
        var response=new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var ack=new RadioAcknowledgements();
        var clips=new List<string>();
        Task<bool> Play(string phrase,byte[] wav,Func<bool> pending)
        {
            Check(pending() && wav.Length>44,"clip not ready");
            clips.Add(phrase);
            return Task.FromResult(true);
        }
        await ack.WarmAsync("en",_=>Task.FromResult(new byte[100]));
        Task cue=Task.CompletedTask;
        void Start(Task pending)
        {
            turns++;
            cue=ack.PlayWhilePendingAsync(pending,"en",250,()=>true,Play);
        }
        model.Outputs=new(["""{"refs":["CarAhead"]}"""]);
        await app.AnswerDriverQuestionAsync("Gap ahead?",s,true,"en",secondTurnStarted:Start);
        Check(turns==0 && model.Outputs.Count==0,"quick question invoked second turn");
        model.Outputs=new(["""{"tool":"sql","sql":"SELECT lap_no,lap_ms FROM v_player_laps WHERE lap_no<0"}"""]);
        var empty=await app.AnswerDriverQuestionAsync("List my laps",s,true,"en",secondTurnStarted:Start);
        Check(turns==0 && empty.ModelFailure=="no_rows","empty query triggered acknowledgement");
        model.Outputs=new(["""{"tool":"sql","sql":"SELECT lap_no,lap_ms FROM v_player_laps"}"""]);
        model.FinalResponse=response.Task;
        var started=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var answer=app.AnswerDriverQuestionAsync("List my laps",s,true,"en",secondTurnStarted:pending=>
        {
            Start(pending);
            started.SetResult();
        });
        await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await cue;
        Check(!answer.IsCompleted && clips.Count==1 && turns==1,"slow turn did not play once");
        s=s with {Timestamp=DateTimeOffset.UtcNow};
        response.SetResult("""{"refs":["selected_laps"]}""");
        Check((await answer).UsedCloudModel && model.Outputs.Count==0,"cue changed reply");
        var pending=new TaskCompletionSource();
        await ack.PlayWhilePendingAsync(pending.Task,"en",250,()=>true,Play);
        Check(clips.Count==2 && clips[0]!=clips[1],"consecutive duplicate");
        await ack.PlayWhilePendingAsync(pending.Task,"en",250,()=>false,Play);
        await ack.PlayWhilePendingAsync(pending.Task,"zh-CN",250,()=>true,Play);
        var fast=ack.PlayWhilePendingAsync(pending.Task,"en",250,()=>true,Play);
        pending.SetResult();
        await fast;
        Check(clips.Count==2,"played for fast, disabled or mismatched voice");
        pending=new TaskCompletionSource();
        var old=ack.PlayWhilePendingAsync(pending.Task,"en",250,()=>true,Play);
        await ack.WarmAsync("zh-CN",_=>Task.FromResult(new byte[100]));
        await old;
        await ack.PlayWhilePendingAsync(pending.Task,"zh-CN",250,()=>true,Play);
        Check(clips.Count==3 && clips.Last().Any(c=>c>127),"wrong language after voice change");
        await ack.PlayWhilePendingAsync(pending.Task,"zh-CN",250,()=>true,(_,_,_)=>throw new IOException());
        await ack.WarmAsync("en",_=>throw new IOException());
        await ack.PlayWhilePendingAsync(pending.Task,"en",250,()=>true,Play);
        Check(clips.Count==3,"failed cache reused old audio");
    }

    public static async Task LapLists()
    {
        var db=new RaceDatabase(Folder());
        var s=Frame();
        var model=new Scripted();
        await using var app=new RaceInteractionCoordinator(()=>s,provider:model,database:db);
        var traces=new List<ModelExchangeTrace>();
        app.ModelExchangeLogged+=traces.Add;
        app.Observe(s);
        Seed(db,s);
        db.RecordLap(new(0,4,1,4,97.123,false,"Hard",73461,"PRIVATE DRIVER",
            null,null,null,0,false,s.Timestamp) { InvalidatingIssues=LapValidityIssue.YellowOrCaution });
        const string completed="請列出我最近 3 個已完成圈的圈號和圈速，包含無效圈。";
        const string recent=" FROM v_player_laps WHERE completed=1 ORDER BY lap_no DESC LIMIT 3";
        async Task<EngineerReply> Ask(string sql, string question=completed, string? reject=null)
        {
            traces.Clear();
            s=s with {Timestamp=DateTimeOffset.UtcNow};
            app.Observe(s);
            model.Outputs=new([JsonSerializer.Serialize(new {tool="sql",sql}),
                """{"refs":["selected_laps"],"answer":"invented 9:59.999"}"""]);
            var reply=await app.AnswerDriverQuestionAsync(question,s,true,"zh-CN");
            var trace=traces.Single(t=>t.Stage=="sql");
            Check(trace.RequestJson.Contains("SELECT") && !trace.RequestJson.Contains("PRIVATE") &&
                !trace.RequestJson.Contains("73461"), "SQL trace leaked data or omitted query structure");
            Check(!reply.Answer.Contains("9:59.999"),"invented wording accepted");
            if (reject!=null)
                Check(!reply.UsedCloudModel && model.Outputs.Count==1 && trace.Outcome==reject,
                    $"expected {reject}, got {trace.Outcome} {reply.Answer}");
            else Check(reply.UsedCloudModel && model.Outputs.Count==0 && trace.Outcome=="verified",reply.ModelFailure??reply.Answer);
            return reply;
        }
        foreach (var columns in new[]{"lap_no,lap_ms","entry_id,lap_no,lap_ms,valid,issues",
            "entry_id,lap_no,lap_ms/1000.0 AS lap_seconds", "lap_no,ROUND(lap_ms*0.001,3) AS lap_s",
            "lap_no,lap_ms,'PRIVATE' AS PRIVATE_ALIAS /* PRIVATE 73461 */"})
        {
            var reply=await Ask("SELECT "+columns+recent);
            Check(reply.Answer.Contains("1:37.123") && reply.Answer.Contains("1:36.900") &&
                reply.Answer.Contains("1:36.400") && !reply.Answer.Contains("1:36.200"),reply.Answer);
        }
        var valid=await Ask("SELECT entry_id,lap_no,lap_ms FROM v_player_laps WHERE valid=1 ORDER BY lap_no DESC LIMIT 3","Last 3 valid laps");
        Check(!valid.Answer.Contains("1:37.123") && valid.Answer.Contains("1:36.200"),valid.Answer);
        // Selecting the fastest lap among the last 3 completed laps (including invalid) keeps natural model answer.
        s=s with {Timestamp=DateTimeOffset.UtcNow};
        app.Observe(s);
        model.Outputs=new([
            """{"tool":"sql","sql":"SELECT lap_no,lap_ms FROM v_player_laps WHERE completed=1 ORDER BY lap_no DESC LIMIT 3"}""",
            """{"refs":["selected_laps"],"answer":"最近三圈里第 2 圈最快，1:36.400。"}"""
        ]);
        var fastestAll=await app.AnswerDriverQuestionAsync("最近 3 個已完成圈裡，哪一圈最快？包含無效圈。",s,true,"zh-CN");
        Check(fastestAll.UsedCloudModel && fastestAll.Answer.Contains("第 2 圈最快") && fastestAll.Answer.Contains("1:36.400"),
            "fastest lap natural wording overwritten: "+fastestAll.Answer);

        s=s with {Timestamp=DateTimeOffset.UtcNow};
        app.Observe(s);
        model.Outputs=new([
            """{"tool":"sql","sql":"WITH recent AS (SELECT lap_no,lap_ms FROM v_player_laps WHERE completed=1 ORDER BY lap_no DESC LIMIT 3) SELECT lap_no,lap_ms FROM recent ORDER BY lap_ms ASC LIMIT 1"}""",
            """{"refs":["lap0"],"answer":"Lap 2 was fastest of your last three completed laps, at 1:36.400."}"""
        ]);
        var fastestSingle=await app.AnswerDriverQuestionAsync("Which of my last 3 completed laps was fastest including invalid laps?",s,true,"en");
        Check(fastestSingle.UsedCloudModel && fastestSingle.Answer.Contains("Lap 2 was fastest") && fastestSingle.Answer.Contains("1:36.400"),
            "fastest lap single-row CTE rejected: "+(fastestSingle.ModelFailure??fastestSingle.Answer));

        s=s with {Timestamp=DateTimeOffset.UtcNow};
        app.Observe(s);
        model.Outputs=new([
            """{"tool":"sql","sql":"SELECT lap_no,lap_ms,valid,completed FROM v_player_laps WHERE completed=1 AND lap_no=2 LIMIT 1"}""",
            """{"refs":["sql_result"],"answer":"Lap 2 was 1:36.400."}"""
        ]);
        var sqlAlias=await app.AnswerDriverQuestionAsync("Tell me my lap 2 time",s,true,"en");
        Check(sqlAlias.UsedCloudModel && sqlAlias.ModelFailure==null && sqlAlias.Answer.Contains("1:36.400"),
            "sql_result alias rejected: "+(sqlAlias.ModelFailure??sqlAlias.Answer));

        await Ask("SELECT lap_no,lap_ms"+recent,"最近三個有效圈","lap_not_in_requested_window");
        await Ask("SELECT lap_no,(lap_ms+1)/1000.0 AS lap_seconds"+recent,reject:"lap_time_mismatch");
        await Ask("SELECT lap_no,lap_ms FROM v_player_laps WHERE lap_no<0",reject:"no_rows");
        await Ask("SELECT lap_no,lap_ms FROM v_player_laps LIMIT 2",reject:"lap_count_mismatch");
        await Ask("SELECT entry_id,lap_no,lap_ms FROM v_laps WHERE lap_no=1",reject:"mixed_lap_owners");
        await Ask("SELECT lap_no,lap_ms FROM v_player_laps UNION ALL SELECT lap_no,lap_ms FROM v_player_laps",reject:"missing_or_duplicate_lap");
        await Ask("SELECT lap_no FROM v_player_laps; DELETE FROM v_laps",reject:"sql_read_rejected");
    }

    public static Task Reminder()
    {
        var now=DateTimeOffset.UtcNow;
        var reports=new SituationReportEngine(new StrategyEngine(),()=>now);
        reports.RemindOnRearGap(1.5);
        bool Trigger(double gap)
        {
            now=now.AddSeconds(61);
            var frame=Frame() with {Timestamp=now,Opponents=[new(7,4,4,5,.1,-gap,96,false,"GT",8)]};
            return reports.BuildAutomatic(frame).SelectedItems.Any(x=>x.EventType=="scheduled_rear_gap");
        }
        Check(Trigger(1.3) && !Trigger(1.4) && !Trigger(1.6) && !Trigger(2.1) && Trigger(1.4),"rear alert hysteresis");
        reports.ResetSession();
        Check(!Trigger(1.3),"alert expired");
        return Task.CompletedTask;
    }


    public static async Task<int> Replay()
    {
        TimeSpan elapsed=TimeSpan.Zero;
        var start=DateTimeOffset.UtcNow;
        await using var source=new DemoTelemetrySource(clock:()=>elapsed,utcNow:()=>start+elapsed);
        source.SelectReplay(true);
        var db=new RaceDatabase(Folder());
        RaceSnapshot? s=null;
        await using var app=new RaceInteractionCoordinator(()=>s,database:db);
        int frames=0;
        for (; elapsed<=TimeSpan.FromMinutes(20) && elapsed<source.Playback.Duration;elapsed+=TimeSpan.FromMilliseconds(250))
        {
            s=await source.ReadAsync(default);
            if (s==null) continue;
            app.Observe(s);
            if (++frames%100==0 && db.Version!=null) await db.FlushAsync();
        }
        var version=db.Version ?? throw new Exception("No valid recording");
        var counts=await db.ReadAsync(version,s!,Empty,"""
            SELECT (SELECT COUNT(entry_id) FROM v_cars_now), (SELECT COUNT(lap_no) FROM v_laps),
              (SELECT COUNT(turn_id) FROM v_corners),(SELECT COUNT(entry_id) FROM v_gap_history)
            """,default);
        Console.WriteLine($"NEC {frames} frames; current run: cars, laps, corners, gaps = {string.Join(", ",counts.Rows[0])}");
        Check(!counts.CoverageGap && counts.Rows[0].All(x=>Convert.ToInt64(x)>0),"recorded coverage");
        // At 20:00 the last three completed laps are all flagged as invalid.
        app.SetProvider(new Scripted { Outputs=new([
            """{"tool":"sql","sql":"SELECT entry_id,lap_no,lap_ms/1000.0 AS lap_seconds,valid FROM v_player_laps WHERE completed=1 ORDER BY lap_no DESC LIMIT 3"}""",
            """{"refs":["selected_laps"]}"""
        ]) });
        var reply=await app.AnswerDriverQuestionAsync("請列出我最近 3 個已完成圈的圈號和圈速，包含無效圈。",s!,true,"zh-CN");
        Check(reply.UsedCloudModel && reply.Answer.Contains("第 13 圈 8:02.314") &&
            reply.Answer.Contains("第 12 圈 8:05.082") && reply.Answer.Contains("第 11 圈 8:02.377"),
            reply.ModelFailure??reply.Answer);
        Console.WriteLine("PASS: NEC 20:00 completed laps (scripted provider): "+reply.Answer);
        source.Seek(TimeSpan.Zero);
        s=await source.ReadAsync(default);
        app.Observe(s!);
        Check(db.Version!=null && db.Version.Run!=version.Run,"recorded seek");
        var reset=await db.ReadAsync(db.Version!,s!,Empty,"SELECT lap_no FROM v_laps",default);
        Check(reset.Rows.Count==0,"earlier laps leaked");
        Console.WriteLine("PASS: replay seek isolated");
        return 0;
    }

    public static async Task<int> Stress()
    {
        var root=Folder();
        var frame=Frame();
        var start=frame.Timestamp;
        var clock=System.Diagnostics.Stopwatch.StartNew();
        var results=new List<double>();
        Console.WriteLine("Synthetic SQLite stress path: "+root);
        await using (var db=new RaceDatabase(root))
        {
            var cars=Enumerable.Range(1,59).Select(i=>new OpponentSnapshot(i,i,i,1,.25,i*.9,120,false,"GT",8,i.ToString(),DriverUserId:i)).ToArray();
            int completed=0;
            for (int second=0;second<86400;second++)
            {
                int lap=(second+1)*700/86400;
                var at=start.AddSeconds(second);
                frame=frame with { Timestamp=at,Lap=completed+1,Opponents=cars,
                    ActiveDriverUserId=500+lap/100,SessionFlags=lap%35==0?8:0,
                    Weather=new(20,22,second<43200?0:.2,second<43200?TrackWetnessState.Dry:TrackWetnessState.ModeratelyWet,false,2) };
                db.Observe(frame);
                if (lap>completed)
                {
                    completed=lap;
                    for (int i=0;i<60;i++)
                    {
                        db.RecordLap(new(i,lap,lap/20,lap%20,120+i*.01,lap%35!=0,"Dry",i==0?frame.ActiveDriverUserId:i,
                            "",null,null,22,0,false,at));
                        if (lap%20==0) db.RecordEvent(new(RaceEventKind.PitEntry,i,lap,null,null,at));
                        if (lap%20==1 && lap>1) db.RecordEvent(new(RaceEventKind.PitExit,i,lap,null,null,at));
                        for(int j=0;j<50;j++)
                            db.RecordPass(new(i,lap,j.ToString(),1.45,at.AddSeconds(-j),j>=40));
                    }
                }
                // Accelerated producer: pace it at checkpoints rather than simulating an unbounded queue.
                if (second%60==59 || lap>(second*700/86400))
                    await db.FlushAsync();
                if (second%1800==1799)
                {
                    var r=await db.ReadAsync(db.Version!,frame,Empty,
                        "SELECT AVG(lap_ms) FROM (SELECT lap_ms FROM v_player_laps WHERE valid=1 ORDER BY lap_no DESC LIMIT 15)",default);
                    results.Add(r.Elapsed.TotalMilliseconds);
                    if (db.Warning!=null) throw new Exception(db.Warning);
                }
            }
            foreach (var (view,want) in new[]{("laps",42000),("corners",1680000),("sectors",420000),("gap_history",59*86400),("weather",17280)})
            {
                // A whole-race scan exceeds the budget intentionally imposed on AI SQL.
                // Verify bounded slices by entry instead of elevating the model's limits.
                long count=0;
                int size=view=="weather"?60:3;
                for (int first=0;first<60;first+=size)
                {
                    var filter=size==60?"":$" WHERE entry_id BETWEEN {first} AND {first+size-1}";
                    var r=await db.ReadAsync(db.Version!,frame,Empty,$"SELECT COUNT(*) FROM v_{view}"+filter,default);
                    count+=Convert.ToInt64(r.Rows[0][0]);
                }
                Console.WriteLine($"{view}: {count}/{want}");
                Check(count==want,view);
            }
        }
        var file=new FileInfo(Directory.GetFiles(root,"race.db",SearchOption.AllDirectories).Single());
        results.Sort();
        Console.WriteLine($"Storage {file.Length/1048576d:F1} MiB, elapsed {clock.Elapsed.TotalSeconds:F1}s, {results.Count} sampled reads P95 {results[(int)Math.Ceiling(.95*results.Count)-1]:F1}ms");
        return file.Length<=2147483648L?0:1;
    }
    private sealed class Scripted : IAiProvider,IRaceQueryProvider
    {
        public string Name=>"Test";
        public bool IsCloud=>true;
        public Queue<string> Outputs=new();
        public Action? WhenAsked;
        public Task<string>? FinalResponse;
        public Task<string> QueryRaceAsync(string instructions,string body,CancellationToken token)
        {
            Check(!body.Contains("__radio_"), "internal verification columns leaked");
            Check(!body.Contains("PRIVATE DRIVER") && !body.Contains("73461"),"private data");
            WhenAsked?.Invoke();
            if (FinalResponse!=null && body.Contains("\"final\":true")) return FinalResponse;
            return Task.FromResult(Outputs.Dequeue());
        }
        public Task<IntentDecision> DetectIntentAsync(string question,CancellationToken token)=>throw new Exception();
        public Task<AiQueryPlan> PlanQueryAsync(AiQueryPlanRequest request,CancellationToken token)=>throw new Exception();
        public Task<string> FormatAnswerAsync(AiRequest request,CancellationToken token)=>throw new Exception();
    }
}
