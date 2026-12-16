import { Instance, Entities, CSInputs, Console } from "cs_script/point_script";

// Local movement preview. Times on the records card, rank, sync and spectators are samples.
const keys = [["W",CSInputs.FORWARD],["A",CSInputs.LEFT],["S",CSInputs.BACK],
              ["D",CSInputs.RIGHT],["C",CSInputs.DUCK],["J",CSInputs.JUMP]];
const enabled = ["STBoard","STBestGap","STKeys","STSpeed","STPre","STSync","STClock","STWatch"];
const samples = [
    ["STMode","mode","BZ Timer"],["STRecord","sr","2:21.000"],
    ["STBestLabel","bestlabel","PB"],["STBest","pb","3:31.000"],["STBestGap","pbgap","[+1:10.000]"],
    ["STRankLabel","ranklabel","排名"],["STRank","rank","44 / 728"],
    ["STSync","sync","88.8%"],["STViewers","viewers","Demo"]
];
let hud;
const state = new Map();
function velocity(pawn) {
    const v = pawn.GetAbsVelocity();
    return Math.round(Math.sqrt(v.x * v.x + v.y * v.y));
}
function timer(seconds) {
    const ms = Math.max(0,Math.floor(seconds * 1000));
    return String(Math.floor(ms/60000)).padStart(2,"0")+":"+
           String(Math.floor(ms/1000)%60).padStart(2,"0")+"."+String(ms%1000).padStart(3,"0");
}
function begin() {
    state.clear();
    hud = undefined;
    // Keep the local movement preview free of bots and round interruptions.
    Console.SetConvar("bot_quota", 0);
    Console.SetConvar("mp_freezetime", 0);
    Console.SetConvar("mp_ignore_round_win_conditions", true);
    Instance.SetNextThink(Instance.GetGameTime());
}
Instance.OnActivate(begin);
Instance.OnScriptReload({after:begin});
Instance.OnPlayerActivate(({player}) => state.delete(player.GetPlayerSlot()));
Instance.OnPlayerDisconnect(({playerSlot}) => state.delete(playerSlot));
Instance.OnPlayerJump(({player}) => {
    const p = player.GetPlayerController();
    if (!p || p.IsBot()) return;
    const s = state.get(p.GetPlayerSlot());
    if (s) {
        s.pre = velocity(player);
        s.jumpUntil = Instance.GetGameTime()+0.12;
    }
});
Instance.SetThink(() => {
    const now = Instance.GetGameTime();
    Instance.SetNextThink(now + 0.025);
    if (!hud || !hud.IsValid()) {
        hud = Entities.FindByName("st_hud_preview")[0];
        if (!hud) return;
        Console.Log("[SharpTimer HUD] Found st_hud_preview, ready for players.");
        state.clear();
    }
    for (const player of Instance.GetAllPlayerControllers()) {
        if (!player.IsValid() || !player.IsConnected() || player.IsBot()) continue;
        const slot = player.GetPlayerSlot();
        const pawn = player.GetPlayerPawn();
        if (!pawn || !pawn.IsValid() || !pawn.IsAlive()) continue;
        let s = state.get(slot);
        if (!s || s.pawn !== pawn) {
            s = {pawn, start:undefined, pre:0, jumpUntil:0, prev:{}};
            state.set(slot,s);
            for (const panel of enabled) hud.SetHasClassForPlayer(slot,panel,"STOn",true);
            for (const [id,key,value] of samples) hud.SetDialogVariableStringForPlayer(slot,id,key,value);
            Console.Log("[SharpTimer HUD] Player panels initialized for slot " + slot);
        }
        const speed = velocity(pawn);
        if (speed > 1 && s.start === undefined) s.start = now;
        const numbers = [["STSpeed","speed",String(speed)],["STPre","pre",String(s.pre)],
                         ["STClock","time",timer(s.start === undefined ? 0 : now-s.start)]];
        for (const [id,key,value] of numbers) {
            if (s.prev[id] !== value) hud.SetDialogVariableStringForPlayer(slot,id,key,value);
            s.prev[id]=value;
        }
        for (const [key,input] of keys) {
            const pressed = pawn.IsInputPressed(input) || (key === "J" && now < s.jumpUntil);
            if (s.prev[key] !== pressed) hud.SetHasClassForPlayer(slot,"STKey"+key,"STDown",pressed);
            s.prev[key]=pressed;
        }
    }
});
