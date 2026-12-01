<?xml version="1.0" encoding="utf-8"?>
<MappingProject xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xmlns:xsd="http://www.w3.org/2001/XMLSchema" Version="1.0">
  <SourceSchemaPath>C:\EDI\TestCases\InstitutionalClaim4010.txt.pdf</SourceSchemaPath>
  <DestinationSchemaPath>D:\REPOS\apeiris\SkiaMapper\outputSchema.xml</DestinationSchemaPath>
  <ActiveFunctoids />
  <Connections>
    <MappingConnection>
      <Id>64b9f79d-b0dc-4b77-8251-fe0bed104d82</Id>
      <Source>
        <Type>SourceNode</Type>
        <NodePath>PdfRegion/a633d3bb-ec85-4ce4-9de3-182f66fb429e</NodePath>
        <FunctoidInstanceId xsi:nil="true" />
        <InputIndex>0</InputIndex>
      </Source>
      <Target>
        <Type>DestinationNode</Type>
        <NodePath>transaction/@ControlNumber</NodePath>
        <FunctoidInstanceId xsi:nil="true" />
        <InputIndex>0</InputIndex>
      </Target>
    </MappingConnection>
  </Connections>
  <PdfMarkedRegions>
    <PdfMarkedRegion>
      <Id>a633d3bb-ec85-4ce4-9de3-182f66fb429e</Id>
      <Name>3a</Name>
      <PageNumber>1</PageNumber>
      <NormalizedX>0.64185697</NormalizedX>
      <NormalizedY>0.018971732</NormalizedY>
      <NormalizedWidth>0.12958558</NormalizedWidth>
      <NormalizedHeight>0.015936255</NormalizedHeight>
      <ExtractedText>756048Q</ExtractedText>
      <LabelOnRight>true</LabelOnRight>
    </PdfMarkedRegion>
  </PdfMarkedRegions>
</MappingProject>