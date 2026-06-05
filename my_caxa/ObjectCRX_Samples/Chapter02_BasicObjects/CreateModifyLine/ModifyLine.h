#pragma once
class CModifyLine
{
public:
	CModifyLine(void);
	~CModifyLine(void);

	static CDraft::ErrorStatus  CModifyLine::ChangeColor(CRxDbObjectId lineid,CAXA::UInt16 colorindex);

};

