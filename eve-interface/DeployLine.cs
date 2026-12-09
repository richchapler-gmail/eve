namespace maas;

// The level a deploy line is reported at. Deploy output goes through AppLog, so the Logs tab is the
// single place logs are read.
public enum DeployLineLevel
{
    Step,
    Detail,
    Success,
    Error
}
