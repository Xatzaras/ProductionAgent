namespace ProductionAgent;
public record SchemaColumn(string Name,string DataType,bool Nullable,int PrimaryKeyOrdinal,string Description);
public record SchemaObject(string Schema,string Name,string Kind,string Description,SchemaColumn[] Columns,string? Definition);
public record SchemaRelation(string Name,string ChildSchema,string ChildTable,string ChildColumn,string ParentSchema,string ParentTable,string ParentColumn,int Ordinal);
public record DatabaseSchema(string Database,DateTimeOffset CapturedAt,bool FullVisibility,SchemaObject[] Objects,SchemaRelation[] Relations,string[] Warnings);
public record SchemaSnapshot(string Revision,DatabaseSchema Data);
