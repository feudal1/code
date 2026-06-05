#include "StdAfx.h"
#include "CreateLine.h"


CCreateLine::CCreateLine(void)
{
}


CCreateLine::~CCreateLine(void)
{
}

CRxDbObjectId CCreateLine::CreateLine(CRxGePoint3d pt3dStart,CRxGePoint3d pt3dEnd)
{
	// 在内存上创建一个新的AcDbLine对象
	//CRxGePoint3d ptStart(0, 0, 0);
	//CRxGePoint3d ptEnd(100, 100, 0);
	CRxDbLine *pLine = new CRxDbLine(pt3dStart, pt3dEnd);
	static bool b_set_color = false;
	if(b_set_color)
	{
		pLine->setColorIndex(1);
	}
	//实体添加到图形数据库
	CRxDbObjectId lineId;
	lineId=CCreateLine::AddToModelSpace(pLine);
	return lineId;

	
}

CRxDbObjectId CCreateLine::AddToModelSpace(CRxDbEntity *pEnt)
{
	// 获得指向块表的指针
	CRxDbBlockTable *pBlockTable;
	crxdbHostApplicationServices()->workingDatabase()->getSymbolTable(pBlockTable, CRxDb::kForRead);


	// 获得指向特定的块表记录（模型空间）的指针
	CRxDbBlockTableRecord *pBlockTableRecord;
	pBlockTable->getAt(CRXDB_MODEL_SPACE, pBlockTableRecord,CRxDb::kForWrite);

	// 将AcDbLine类的对象添加到块表记录中
	CRxDbObjectId lineId;
	pBlockTableRecord->appendAcDbEntity(lineId, pEnt);


	// 关闭图形数据库的各种对象
	pBlockTable->close();
	pBlockTableRecord->close();
	//me
	//pEnt->close();

	return lineId;
}
