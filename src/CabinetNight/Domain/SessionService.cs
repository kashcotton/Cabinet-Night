using CabinetNight.Config;
using CabinetNight.Data;

namespace CabinetNight.Domain;

public sealed class SessionService(Db db, Func<AppSettings> settings)
{
    public string SessionId
    {
        get
        {
            var id = db.Get("session_id");
            if (id is null) { id = NewId(); db.Set("session_id", id); db.Set("session_started", Db.Now().ToString()); }
            return id;
        }
    }

    public long StartedAt => long.TryParse(db.Get("session_started"), out var t) ? t : Db.Now();

    public QueueMode Mode
    {
        get => AppSettings.TryModeFromWire(db.Get("mode"), out var m) ? m : settings().DefaultMode;
        set => db.Set("mode", AppSettings.ModeToWire(value));
    }

    public string NewSession()
    {
        return db.Tx(() =>
        {
            db.Exec("UPDATE queue SET status='skipped', ended_at=$t WHERE session_id=$s AND status IN ('queued','ready','playing')",
                ("$t", Db.Now()), ("$s", SessionId));
            var id = NewId();
            db.Set("session_id", id);
            db.Set("session_started", Db.Now().ToString());
            db.Exec("DELETE FROM kv WHERE key='mode'");
            return id;
        });
    }

    static string NewId() => Guid.NewGuid().ToString("N")[..12];
}
