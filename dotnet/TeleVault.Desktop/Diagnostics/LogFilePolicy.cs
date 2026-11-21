namespace TeleVault.Diagnostics;

internal readonly record struct LogFilePolicy(long SegmentBytes, long ArchiveBytes, string MaximumAge, string Schedule)
{
    private const long ProductionSegmentBytes = 16_777_216;
    private const long MaximumRecordBytes = 12_288;

    internal const long ProductionBudgetBytes = 2_000_000_000;
    internal const string MinuteSchedule = "0 * * * * ?";
    internal const string WeeklyAge = "P7D";

    // Reserve room for the active segment and for one segment crossing rollover.
    internal static LogFilePolicy Production { get; } = new(ProductionSegmentBytes,
        ProductionBudgetBytes - 2 * (ProductionSegmentBytes + MaximumRecordBytes), WeeklyAge, MinuteSchedule);

    internal string Configuration(bool structured = false) => FormattableString.Invariant($$"""
        <Configuration shutdownHook="disable">
          <Appenders>
            <RollingFile name="Probe" fileName="${sys:teleVaultLogDir}/active.log"
                         filePattern="${sys:teleVaultLogDir}/televault.%d{yyyy-MM-dd-HH-mm-ss}{UTC}.%02i.log"
                         immediateFlush="true" ignoreExceptions="false">
              {{(structured ? StructuredLayout : """<JsonTemplateLayout eventTemplateUri="classpath:JsonLayout.json"/>""")}}
              <Policies>
                <OnStartupTriggeringPolicy/>
                <CronTriggeringPolicy schedule="{{Schedule}}" evaluateOnStartup="true"/>
                <SizeBasedTriggeringPolicy size="{{SegmentBytes}}"/>
              </Policies>
              <DefaultRolloverStrategy fileIndex="nomax">
                <Delete basePath="${sys:teleVaultLogDir}" maxDepth="1">
                  <SortByModificationTime recentFirst="true"/>
                  <IfFileName glob="televault.*.log">
                    <IfAny>
                       <IfLastModified age="{{MaximumAge}}"/>
                       <IfAccumulatedFileSize exceeds="{{ArchiveBytes}}"/>
                    </IfAny>
                  </IfFileName>
                </Delete>
              </DefaultRolloverStrategy>
            </RollingFile>
          </Appenders>
          <Loggers><Root level="trace"><AppenderRef ref="Probe"/></Root></Loggers>
        </Configuration>
        """).ReplaceLineEndings("\r\n");

    private const string StructuredLayout = """
        <JsonTemplateLayout eventTemplate='{"$resolver":"map"}'/>
        """;
}
