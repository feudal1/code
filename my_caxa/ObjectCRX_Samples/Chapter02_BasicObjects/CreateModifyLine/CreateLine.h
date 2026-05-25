#pragma once

#include "dbapserv.h"

//对象头文件
#include "dbents.h"
class CCreateLine
{
public:
	CCreateLine(void);
	~CCreateLine(void);
	static CRxDbObjectId CreateLine(CRxGePoint3d pt3dStart,CRxGePoint3d pt3dEnd);

private:
	static CRxDbObjectId AddToModelSpace(CRxDbEntity *pEnt);
	
};

